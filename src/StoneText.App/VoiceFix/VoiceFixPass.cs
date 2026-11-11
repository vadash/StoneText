namespace StoneText.App.VoiceFix;

/// <summary>
/// One sequential fix-up pass over a draft with ordered entry failover. Entries are tried in env
/// line order; a block is atomic, so any entry error replays the whole block on the next entry and
/// never resumes mid-block. A long <c>Retry-After</c> parks that entry until the deadline without
/// holding the pass. Spend, billing, and quota faults abort at once; credentials, URL, model,
/// request-rejection, and refusal faults move to the next entry and abort only when every entry
/// fails deterministically. Only when every entry has spent its retryable budget (or is parked)
/// does the pass show a cancellable countdown, reset the per-pass budgets, and replay the ordered
/// list from the first entry. The draft is the pass state, so a cancelled pass resumes at the
/// first block without a validated reply.
/// </summary>
internal sealed class VoiceFixPass
{
    /// <summary>The ordered wait before an exhausted list replays; the one runtime wait constant.</summary>
    internal static readonly TimeSpan ReplayDelay = TimeSpan.FromMinutes(10);

    /// <summary>The per-entry retryable-attempt budget of one pass; the replay clears it.</summary>
    internal const int TransientBudget = 2;

    private const int CharactersPerToken = 4;
    private const int PromptTokenOverhead = 3000;
    private static readonly TimeSpan CountdownTick = TimeSpan.FromSeconds(1);

    private readonly IReadOnlyList<VoiceFixEntry> _entries;
    private readonly VoiceFixClient _client;
    private readonly string _systemPrefix;
    private readonly IReadOnlySet<string> _roster;
    private readonly Action<string> _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _replayDelay;

    // Scoped to this pass: a retryable failure spends the entry's budget and a long Retry-After
    // parks it until the deadline. Only the timed replay clears either.
    private readonly int[] _retryableFailures;
    private readonly DateTimeOffset?[] _parkedUntil;
    private readonly string[] _lastConditions;

    internal VoiceFixPass(
        IReadOnlyList<VoiceFixEntry> entries,
        VoiceFixClient client,
        string systemPrefix,
        IReadOnlySet<string> roster,
        Action<string>? log = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? replayDelay = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(systemPrefix);
        ArgumentNullException.ThrowIfNull(roster);
        if (entries.Count == 0)
            throw new ArgumentException("A fix-up pass needs at least one LLM entry.", nameof(entries));

        _entries = entries;
        _client = client;
        _systemPrefix = systemPrefix;
        _roster = roster;
        _log = log ?? (_ => { });
        _delay = delay ?? (static (wait, cancellation) => Task.Delay(wait, cancellation));
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
        _replayDelay = replayDelay ?? ReplayDelay;
        _retryableFailures = new int[entries.Count];
        _parkedUntil = new DateTimeOffset?[entries.Count];
        _lastConditions = new string[entries.Count];
        EntryName = entries[0].Name;
    }

    /// <summary>The entry of the last validated block; the checkpoint names the entry that finished.</summary>
    internal string EntryName { get; private set; }

    /// <summary>
    /// The request-size estimate the pre-call limit check uses: the transmitted characters over
    /// four, plus one fixed overhead for the prefix, roster, and reply shape. Token limits come
    /// only from configuration; the client never probes a model's ceiling.
    /// </summary>
    internal static int EstimatePromptTokens(VoiceFixUserBlock block, string systemPrefix)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(systemPrefix);
        return (block.Text.Length + systemPrefix.Length) / CharactersPerToken + PromptTokenOverhead;
    }

    /// <summary>
    /// Runs the draft's remaining blocks in order and returns the same draft, now carrying every
    /// validated block. Progress reports bracket each block and each failover attempt, so the pane
    /// can name the entry being tried, the block being worked on, and the corrections accepted so
    /// far; an exhausted list reports the countdown before its ordered replay.
    /// </summary>
    internal async Task<VoiceFixDraft> RunAsync(
        VoiceFixDraft draft, IProgress<VoiceFixProgress>? progress, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(draft);
        while (true)
        {
            int index = draft.ResumeBlockIndex;
            if (index < 0)
                return draft;
            cancellation.ThrowIfCancellationRequested();
            VoiceFixPlannedBlock block = draft.Blocks[index];
            VoiceFixOutcome? outcome = await TryBlockAsync(block, draft, progress, cancellation)
                .ConfigureAwait(false);
            if (outcome is null)
            {
                await CountdownAsync(draft, progress, cancellation).ConfigureAwait(false);
                continue;
            }
            draft.Record(index, outcome.Corrections);
            progress?.Report(draft.Progress(VoiceFixPassPhase.Running, EntryName));
        }
    }

    /// <summary>
    /// Tries one whole block against the ordered entries and returns its validated outcome, or
    /// null when every entry is out of retryable capacity and the timed replay is the only way
    /// forward. A deterministic list aborts without sleeping.
    /// </summary>
    private async Task<VoiceFixOutcome?> TryBlockAsync(
        VoiceFixPlannedBlock block,
        VoiceFixDraft draft,
        IProgress<VoiceFixProgress>? progress,
        CancellationToken cancellation)
    {
        bool retryableExhausted = false;
        bool parked = false;
        int estimate = EstimatePromptTokens(block.UserBlock, _systemPrefix);

        for (int index = 0; index < _entries.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            VoiceFixEntry entry = _entries[index];

            if (entry.MaxInputTokens < estimate)
            {
                _lastConditions[index] = $"skip: max_input_tokens {entry.MaxInputTokens} is below the estimated {estimate} tokens";
                _log($"voice-fix block '{block.Name}': skipping entry '{entry.Name}' — {_lastConditions[index]}");
                continue;
            }

            if (_retryableFailures[index] >= TransientBudget)
            {
                retryableExhausted = true;
                _log($"voice-fix block '{block.Name}': entry '{entry.Name}' spent its retryable budget for this pass");
                continue;
            }

            if (_parkedUntil[index] is { } parkedUntil && parkedUntil > _clock())
            {
                parked = true;
                _log($"voice-fix block '{block.Name}': entry '{entry.Name}' is parked until {parkedUntil:O}");
                continue;
            }
            _parkedUntil[index] = null;

            progress?.Report(draft.Progress(VoiceFixPassPhase.Running, entry.Name));
            try
            {
                VoiceFixOutcome outcome = await _client.FixBlockAsync(
                    entry,
                    _systemPrefix,
                    block.UserBlock,
                    _roster,
                    block.Name,
                    _log,
                    cancellation).ConfigureAwait(false);
                EntryName = entry.Name;
                _lastConditions[index] = "";
                return outcome;
            }
            catch (VoiceFixFailedException failure)
            {
                _lastConditions[index] = failure.Message;
                _log($"voice-fix block '{block.Name}': entry '{entry.Name}' failed ({failure.Kind}); {NextAction(failure.Kind)}");
                switch (failure.Kind)
                {
                    case VoiceFixFailureKind.SpendLimit:
                        throw new VoiceFixAbortException(failure.Message);
                    case VoiceFixFailureKind.RateLimited:
                        _parkedUntil[index] = _clock() + (failure.RetryAfter ?? _replayDelay);
                        parked = true;
                        break;
                    case VoiceFixFailureKind.TransientExhausted:
                        _retryableFailures[index] = TransientBudget;
                        retryableExhausted = true;
                        break;
                    default:
                        break;
                }
            }
        }

        if (retryableExhausted || parked)
            return null;

        throw new VoiceFixAbortException(
            $"Voice fix aborted: every entry failed without a retryable condition — {string.Join("; ", _lastConditions.Where(condition => condition.Length > 0))}");
    }

    /// <summary>
    /// The visible 10-minute countdown between an exhausted list and its ordered replay. Each
    /// tick reports the remaining time through the stage, the wait observes the caller's token so
    /// Cancel ends it at once, and the replay clears the per-pass budgets and parked deadlines.
    /// </summary>
    private async Task CountdownAsync(
        VoiceFixDraft draft,
        IProgress<VoiceFixProgress>? progress,
        CancellationToken cancellation)
    {
        _log($"voice-fix: every entry is out of retryable capacity; replaying the ordered list in {_replayDelay.TotalMinutes:0} minutes");
        DateTimeOffset deadline = _clock() + _replayDelay;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            TimeSpan remaining = deadline - _clock();
            if (remaining <= TimeSpan.Zero)
                break;
            progress?.Report(draft.Progress(VoiceFixPassPhase.Waiting, retryIn: remaining));
            await _delay(remaining < CountdownTick ? remaining : CountdownTick, cancellation)
                .ConfigureAwait(false);
        }
        Array.Fill(_retryableFailures, 0);
        Array.Fill(_parkedUntil, (DateTimeOffset?)null);
        _log("voice-fix: replaying the ordered entry list from the first entry");
    }

    private static string NextAction(VoiceFixFailureKind kind) => kind switch
    {
        VoiceFixFailureKind.RateLimited => "parking it and moving on",
        VoiceFixFailureKind.TransientExhausted => "it is out of retryable capacity for this pass",
        _ => "moving to the next entry",
    };
}

/// <summary>
/// An abort ends the pass with a named error: the failing entry and its condition live in the
/// message, and no correction from the incomplete pass reaches the result.
/// </summary>
internal sealed class VoiceFixAbortException(string message) : Exception(message)
{
}
