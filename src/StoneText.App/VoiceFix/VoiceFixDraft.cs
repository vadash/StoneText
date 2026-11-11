using StoneText.App.Analysis;

namespace StoneText.App.VoiceFix;

/// <summary>The fix-up stage's pass state as the rail and pane report it.</summary>
internal enum VoiceFixPassPhase
{
    NotRun,
    Running,
    Waiting,
    Corrected,
    Skipped,
    Failed,
}

/// <summary>
/// One progress report of a fix-up pass: the phase, the block being worked on, the block count,
/// the running accepted-correction count, the entry in use, and the countdown remaining when the
/// ordered list waits to replay. The pane and rail text live with the facts so no reader composes
/// them.
/// </summary>
internal sealed record VoiceFixProgress(
    VoiceFixPassPhase Phase,
    int BlockNumber,
    int BlockCount,
    int Corrections,
    string? EntryName = null,
    string? Error = null,
    TimeSpan? RetryIn = null)
{
    /// <summary>The rail line: Not run, block progress, the retry countdown, Corrected (n), Skipped, or the named error.</summary>
    public string RailText => Phase switch
    {
        VoiceFixPassPhase.NotRun => "Not run",
        VoiceFixPassPhase.Running => BlockCount == 0 ? "Running" : BlockText(),
        VoiceFixPassPhase.Waiting => $"Retrying in {RetryText()}",
        VoiceFixPassPhase.Corrected => $"Corrected ({Corrections})",
        VoiceFixPassPhase.Skipped => "Skipped",
        VoiceFixPassPhase.Failed => Error ?? "Failed",
        _ => throw new InvalidOperationException($"No rail text is defined for {Phase}."),
    };

    /// <summary>The pane line: block x of y, the running correction count, and the entry in use.</summary>
    public string PaneText => Phase switch
    {
        VoiceFixPassPhase.NotRun => "",
        VoiceFixPassPhase.Running => $"{BlockText()} — {CorrectionsText()}{EntryText()}",
        VoiceFixPassPhase.Waiting => $"{BlockText()} — {CorrectionsText()} — retrying in {RetryText()}",
        VoiceFixPassPhase.Corrected => $"Corrected ({Corrections}){EntryText()}",
        VoiceFixPassPhase.Skipped => "Skipped — keeping BookNLP voices",
        VoiceFixPassPhase.Failed => $"{BlockText()} — {CorrectionsText()}{EntryText()}",
        _ => throw new InvalidOperationException($"No pane text is defined for {Phase}."),
    };

    private string BlockText() =>
        $"Block {BlockNumber} of {BlockCount}";

    private string CorrectionsText() =>
        $"{Corrections} corrections";

    private string EntryText() =>
        EntryName is null ? "" : $" — {EntryName}";

    private string RetryText()
    {
        TimeSpan remaining = RetryIn ?? TimeSpan.Zero;
        return remaining > TimeSpan.Zero
            ? $"{(int)remaining.TotalMinutes}:{remaining.Seconds:00}"
            : "0:00";
    }
}

/// <summary>
/// The session-memory draft of one fix-up pass: the planned blocks and the corrections of every
/// block that validated. Cancel keeps the draft and the stage returns to idle; a later run in the
/// same session resumes at the first unvalidated block. Nothing here writes to disk or settles
/// the stage.
/// </summary>
internal sealed class VoiceFixDraft
{
    private readonly VoiceFixPlannedBlock[] _blocks;
    private readonly IReadOnlyList<VoiceFixCorrection>?[] _corrections;

    public VoiceFixDraft(IReadOnlyList<VoiceFixPlannedBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        _blocks = blocks.ToArray();
        _corrections = new IReadOnlyList<VoiceFixCorrection>?[_blocks.Length];
    }

    public IReadOnlyList<VoiceFixPlannedBlock> Blocks => _blocks;

    public int BlockCount => _blocks.Length;

    /// <summary>The first block without a validated reply, or -1 once every block has one.</summary>
    public int ResumeBlockIndex => Array.FindIndex(_corrections, corrections => corrections is null);

    public bool IsComplete => ResumeBlockIndex < 0;

    /// <summary>The accepted corrections across every validated block so far.</summary>
    public int Corrections => _corrections.Sum(corrections => corrections?.Count ?? 0);

    /// <summary>Every validated block in plan order, ready for the one-update apply.</summary>
    public IReadOnlyList<VoiceFixAppliedBlock> ValidatedBlocks
    {
        get
        {
            var validated = new List<VoiceFixAppliedBlock>();
            for (int index = 0; index < _blocks.Length; index++)
            {
                if (_corrections[index] is IReadOnlyList<VoiceFixCorrection> corrections)
                {
                    validated.Add(new VoiceFixAppliedBlock(
                        _blocks[index].Chapter,
                        _blocks[index].UserBlock,
                        corrections));
                }
            }
            return validated;
        }
    }

    /// <summary>Keeps a block's validated corrections; the later reply for an index wins.</summary>
    public void Record(int blockIndex, IReadOnlyList<VoiceFixCorrection> corrections)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(blockIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(blockIndex, _blocks.Length);
        ArgumentNullException.ThrowIfNull(corrections);
        _corrections[blockIndex] = corrections.ToArray();
    }

    /// <summary>Applies every validated block in one update; an unvalidated block changes nothing.</summary>
    public AnalysisResult Apply(AnalysisResult analysis) =>
        VoiceFixApplier.Apply(analysis, ValidatedBlocks);

    public VoiceFixProgress Progress(
        VoiceFixPassPhase phase,
        string? entryName = null,
        string? error = null,
        TimeSpan? retryIn = null)
    {
        int resume = ResumeBlockIndex;
        int current = resume >= 0 ? resume + 1 : BlockCount;
        return phase switch
        {
            VoiceFixPassPhase.NotRun => new VoiceFixProgress(phase, 0, BlockCount, Corrections),
            VoiceFixPassPhase.Running => new VoiceFixProgress(
                phase, current, BlockCount, Corrections, entryName),
            VoiceFixPassPhase.Waiting => new VoiceFixProgress(
                phase, current, BlockCount, Corrections, RetryIn: retryIn),
            VoiceFixPassPhase.Corrected => new VoiceFixProgress(
                phase, BlockCount, BlockCount, Corrections, entryName),
            VoiceFixPassPhase.Skipped => new VoiceFixProgress(phase, 0, BlockCount, 0),
            VoiceFixPassPhase.Failed => new VoiceFixProgress(
                phase, current, BlockCount, Corrections, entryName, error),
            _ => throw new InvalidOperationException($"No progress is defined for {phase}."),
        };
    }
}
