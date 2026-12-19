using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Text;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// An online voice that fails is retried once and then replaced by the role's reserved offline
/// voice for the rest of the run. The replacement audio is committed under the provider that wrote
/// it, so a resume reuses it instead of asking the online provider again. A refusal the provider
/// would repeat, and an offline provider's own failure, keep today's behaviour: one attempt, a
/// recorded failure, and a run that stops.
/// </summary>
public sealed partial class FallbackRunTests
{
    private static readonly string WavProviderId = ScriptedProviderDescriptions.WavProviderId;

    [Fact]
    public async Task A_transient_online_outage_retries_three_times_and_keeps_the_primary_voice()
    {
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        int edgeCalls = 0;
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref edgeCalls) <= 3)
                {
                    throw new TtsFailedException(
                        "The Edge service closed the connection.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return writeMp3(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-retry"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(0, status.FallbackChunks);
        Assert.Empty(status.FallbackRoles);
        // Ten chunks, three failed attempts on the first, ten commits: three retries are the extras.
        Assert.Equal(13, edge.Requests.Count);
        TtsSynthesisRequest[] firstFour = [.. edge.Requests.Take(4)];
        Assert.Equal([0, 1, 2, 3], firstFour.Select(request => request.AttemptIndex).ToArray());
        Assert.Single(firstFour.Select(request => request.Text).Distinct());
        Assert.Empty(phonon.Requests);

        Assert.Equal(10, observer.Records.Count);
        Assert.All(observer.Records.Values, record => Assert.Equal(EdgeProvider.ProviderId, ProviderOf(record)));
        Assert.All(observer.Records.Values, record => Assert.Equal("mp3", ContainerOf(record)));
    }

    [Fact]
    public async Task A_run_that_needed_no_fallback_reports_none()
    {
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-none"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        // A retry that succeeded is not a fallback: the role kept its own voice for the book.
        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(10, status.CompletedChunks);
        Assert.Equal(0, status.FallbackChunks);
        Assert.Empty(status.FallbackRoles);
        Assert.Empty(phonon.Requests);
    }

    [Fact]
    public async Task A_role_whose_edge_attempts_all_fail_is_voiced_by_its_fallback_for_the_book()
    {
        FallbackScenario scenario = await RunFallbackAsync("fallback-switch");
        int[] narratorChunks = scenario.NarratorChunks;
        Assert.NotEmpty(narratorChunks);
        Assert.True(
            narratorChunks.Length > 1,
            "The scenario needs one retried chunk and at least one later chunk of the same role.");

        Assert.Equal(ConversionPhase.Completed, scenario.Ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(10, scenario.Observer.Records.Count);
        Assert.All(narratorChunks, index => Assert.Equal("wav", ContainerOf(scenario.Observer.Records[index])));
        Assert.All(narratorChunks, index => Assert.Equal(WavProviderId, ProviderOf(scenario.Observer.Records[index])));
        Assert.All(
            narratorChunks,
            index => Assert.Equal(
                ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceIdOf(scenario.Observer.Records[index])));
        Assert.All(
            scenario.Observer.Records.Where(record => !narratorChunks.Contains(record.Key)),
            record =>
            {
                Assert.Equal("mp3", ContainerOf(record.Value));
                Assert.Equal(EdgeProvider.ProviderId, ProviderOf(record.Value));
            });

        // Three retries on the failing chunk, then no further Edge attempt for the role.
        TtsSynthesisRequest[] narratorRequests =
            [.. scenario.Edge.Requests.Where(request => request.Voice.VoiceId == ReadyBook.NarratorVoice)];
        Assert.Equal(4, narratorRequests.Length);
        Assert.Equal([0, 1, 2, 3], narratorRequests.Select(request => request.AttemptIndex).ToArray());
        Assert.Equal(scenario.Observer.Texts[narratorChunks[0]], narratorRequests[0].Text);
        Assert.Equal(narratorRequests[0].Text, narratorRequests[1].Text);
        Assert.Equal(narratorChunks.Length, scenario.Phonon.Requests.Count);
        Assert.All(
            scenario.Phonon.Requests,
            request => Assert.Equal(ScriptedProviderDescriptions.FemaleFallbackVoice, request.Voice.VoiceId));
    }

    [Fact]
    public async Task A_fallback_chunk_records_the_provider_and_wav_container_that_produced_it()
    {
        FallbackScenario scenario = await RunFallbackAsync("fallback-record");
        int fallbackIndex = scenario.NarratorChunks[0];
        JsonElement record = scenario.Observer.Records[fallbackIndex];

        Assert.Equal(WavProviderId, ProviderOf(record));
        Assert.Equal(ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceIdOf(record));
        Assert.Equal("wav", ContainerOf(record));
        Assert.Equal(
            $"native/chunk-{fallbackIndex:D6}.wav",
            record.GetProperty("relative_native_path").GetString());
        Assert.Equal(JsonValueKind.Null, record.GetProperty("format").GetProperty("target_bitrate_bps").ValueKind);

        // The committed file is real WAV audio, not an MP3 renamed: the measurer reads its header.
        Assert.NotNull(scenario.FallbackAudio);
        Assert.Equal("wav", scenario.FallbackAudio!.Container);
        Assert.Equal(24000, scenario.FallbackAudio.SampleRateHz);
        Assert.Null(scenario.FallbackAudio.TargetBitrateBps);
    }

    [Fact]
    public async Task A_resumed_run_reuses_the_fallback_chunk_without_asking_edge_for_it()
    {
        ScriptedProvider edge = NarratorRefusingEdge();
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-resume"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var interrupted = new RunObserver(ready);
        var cancelOnFallback = new TeeProgress(
            interrupted.Progress,
            new InlineProgress(_ =>
            {
                if (FallbackEntry(ready) is not null)
                    ready.Workflow.CancelConversion();
            }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, cancelOnFallback));

        JsonNode fallbackEntry = FallbackEntry(ready)!;
        int fallbackIndex = fallbackEntry["chunk_index"]!.GetValue<int>();
        string fallbackText = interrupted.Texts[fallbackIndex];
        JsonArray committedByInterrupt = ConversionTestSupport.ReadNode(ready.Tree.Recovery)!["chunks"]!.AsArray();
        int seeded = committedByInterrupt.Count;
        Assert.True(seeded < interrupted.Texts.Length, $"The interrupt committed every chunk ({seeded}).");
        int seededFallback = committedByInterrupt.Count(
            entry => entry?["provider"]?.GetValue<string>() == WavProviderId);

        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        var resumedEdge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (string.Equals(request.Text, fallbackText, StringComparison.Ordinal))
                    throw new InvalidOperationException("a resumed run must not re-synthesize");
                return writeMp3(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        BookWorkflow resumed = ReadyWorkflow.Open(ready.DataRoot, resumedEdge);
        var observer = new RunObserver(ready);

        await resumed.ResumeConversionAsync(CancellationToken.None, observer.Progress);

        Assert.Equal(ConversionPhase.Completed, resumed.ReadSnapshot().Conversion.Phase);
        Assert.DoesNotContain(
            resumedEdge.Requests, request => string.Equals(request.Text, fallbackText, StringComparison.Ordinal));
        Assert.Equal(interrupted.Texts.Length - seeded, resumedEdge.Requests.Count);
        Assert.Equal(WavProviderId, ProviderOf(observer.Records[fallbackIndex]));
        Assert.Equal(
            ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceIdOf(observer.Records[fallbackIndex]));
        Assert.Equal("wav", ContainerOf(observer.Records[fallbackIndex]));
        // The chunk the earlier attempt already voiced with the fallback is part of the resume's
        // report: a seeded chunk counts by the voice its commit recorded, exactly like a fresh one.
        // Edge recovered for the resumed run, so no later chunk switches and the seeded one is all.
        ConversionStatus resumedStatus = resumed.ReadSnapshot().Conversion;
        Assert.True(seededFallback > 0, "The interrupt must have committed a fallback chunk.");
        Assert.Equal(seededFallback, resumedStatus.FallbackChunks);
        Assert.Equal([observer.NarratorRole], resumedStatus.FallbackRoles);
    }

    [Fact]
    public async Task A_role_whose_fallback_also_fails_ends_the_conversion_and_commits_nothing()
    {
        ScriptedProvider edge = NarratorRefusingEdge();
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) => throw new TtsFailedException(
                "The offline voice module exited.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.Synthesis),
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-broken"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(observer.Roles[0], failure.Role);
        Assert.Contains("failed as well", failure.Reason, StringComparison.Ordinal);
        Assert.Equal(4, edge.Requests.Count);
        Assert.Single(phonon.Requests);
        Assert.Empty(NativeFiles(ready));
    }

    [Fact]
    public async Task The_run_reports_the_fallback_chunks_and_the_roles_they_belong_to()
    {
        FallbackScenario scenario = await RunFallbackAsync("fallback-report");

        ConversionStatus status = scenario.Ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(scenario.NarratorChunks.Length, status.FallbackChunks);
        Assert.Equal([scenario.Observer.NarratorRole], status.FallbackRoles);

        // The report is a summary, not a read of the work tree: the completed run removed it and
        // the completed status still names the chunks and the role.
        Assert.False(Directory.Exists(scenario.Ready.Tree.Root));
        ConversionStatus settled = scenario.Ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(scenario.NarratorChunks.Length, settled.FallbackChunks);
        Assert.Equal([scenario.Observer.NarratorRole], settled.FallbackRoles);
    }

    [Fact]
    public async Task Cancelling_a_run_while_an_edge_chunk_is_in_flight_never_switches_the_role()
    {
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (_, _, cancellation) =>
            {
                inFlight.TrySetResult();
                // The run signals the running request through its real token, and the provider's
                // own cancellation is the outcome: it never returns audio the run would commit.
                cancellation.WaitHandle.WaitOne();
                cancellation.ThrowIfCancellationRequested();
                throw new InvalidOperationException("A cancelled request never completes.");
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-cancel"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);

        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress);
        await inFlight.Task.WaitAsync(TimeSpan.FromSeconds(10));
        ready.Workflow.CancelConversion();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        // No retry and no replacement: a cancelled chunk is a stopped run, not a failed voice.
        Assert.Single(edge.Requests);
        Assert.Empty(phonon.Requests);
        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Cancelled, status.Phase);
        Assert.Equal(0, status.FallbackChunks);
        Assert.Empty(status.FallbackRoles);
    }

    [Fact]
    public async Task Online_retries_use_bounded_deterministic_backoff_delays()
    {
        List<TimeSpan> first = await RunTransientOnlineOutageAsync("fallback-backoff-first");
        List<TimeSpan> second = await RunTransientOnlineOutageAsync("fallback-backoff-second");

        Assert.Equal(3, first.Count);
        Assert.InRange(first[0], TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.5));
        Assert.InRange(first[1], TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6.25));
        Assert.InRange(first[2], TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(15));
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task A_role_probes_its_assigned_voice_after_twenty_fallback_chunks_and_recovers()
    {
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        int edgeCalls = 0;
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId == ReadyBook.NarratorVoice
                    && Interlocked.Increment(ref edgeCalls) <= 4)
                {
                    throw new TtsFailedException(
                        "The Edge service is unreachable.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return writeMp3(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-twenty-probe"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon],
            analysisFactory: _ => ConversionTestSupport.AnalysisFor("[]"),
            bookBuilder: LongNarratorBook);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.True(status.TotalChunks > 21, $"The long book planned only {status.TotalChunks} chunks.");
        // Chunks 0..19 used the fallback voice; chunk 20 probed the assigned voice and restored it,
        // so every later chunk used Edge again.
        Assert.Equal(20, status.FallbackChunks);
        Assert.Equal([SynthesisChunkPlanner.NarratorRole], status.FallbackRoles);
        Assert.Equal(20, phonon.Requests.Count);
        Assert.Equal(status.TotalChunks - 16, edge.Requests.Count);
        Assert.Equal([SynthesisChunkPlanner.NarratorRole], status.FallbackRecoveries);
    }

    [Fact]
    public async Task A_failed_cooldown_probe_resets_the_window_and_keeps_the_fallback_voice()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        bool advanced = false;
        ScriptedProvider edge = NarratorRefusingEdge();
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) =>
            {
                if (!advanced)
                {
                    advanced = true;
                    now = now.AddMinutes(5);
                }
                return ScriptedProvider.WavWriting(
                    ConversionTestSupport.WavFrames(2400), declaredSamples: 2400)(
                    request, settings, cancellation);
            },
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-probe-failed"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon],
            clock: () => now);
        var observer = new RunObserver(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        int[] narratorChunks = observer.ChunksOf(observer.NarratorRole);
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        // Four attempts on the switching chunk, one single probe on the next narrator chunk, then
        // no further Edge attempt while the restarted cooldown stands.
        Assert.Equal(
            5, edge.Requests.Count(request => request.Voice.VoiceId == ReadyBook.NarratorVoice));
        Assert.Equal(narratorChunks.Length, phonon.Requests.Count);
        Assert.Equal(narratorChunks.Length, status.FallbackChunks);
        Assert.Equal([SynthesisChunkPlanner.NarratorRole], status.FallbackSwitches.Select(change => change.Role));
        Assert.Empty(status.FallbackRecoveries);
    }

    private static async Task<List<TimeSpan>> RunTransientOnlineOutageAsync(string caseDirectory)
    {
        var delays = new List<TimeSpan>();
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        int edgeCalls = 0;
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref edgeCalls) <= 3)
                {
                    throw new TtsFailedException(
                        "The Edge service closed the connection.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return writeMp3(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory(caseDirectory),
            edge,
            requestedConcurrency: 1,
            extraProviders: [FallbackProvider()],
            retryDelay: (delay, _) =>
            {
                lock (delays)
                    delays.Add(delay);
                return Task.CompletedTask;
            });

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        return delays;
    }

    private static EpubBuilder LongNarratorBook(EpubBuilder builder)
    {
        string[] hrefs = [.. Enumerable.Range(1, 25).Select(index => $"Text/ch{index:D2}.xhtml")];
        foreach (string href in hrefs)
            builder.AddChapter(href, "It began quietly.");
        return builder.SetSpineOrder(hrefs);
    }

    private sealed record FallbackScenario(
        ReadyWorkflow Ready,
        ScriptedProvider Edge,
        ScriptedProvider Phonon,
        RunObserver Observer,
        int[] NarratorChunks,
        NativeAudioInfo? FallbackAudio);

    /// <summary>
    /// Binds an Edge provider that always fails the narrator's voice and a Phonon provider that
    /// writes real WAV, then runs the conversion to its end so the fallback chunks are committed.
    /// </summary>
    private static async Task<FallbackScenario> RunFallbackAsync(string caseDirectory)
    {
        ScriptedProvider edge = NarratorRefusingEdge();
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory(caseDirectory),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);
        NativeAudioInfo? fallbackAudio = null;
        var progress = new TeeProgress(
            observer.Progress,
            new InlineProgress(report =>
            {
                if (report.Stage == "finalized")
                    fallbackAudio = observer.MeasureFallback();
            }));

        await ready.Workflow.StartConversionAsync(CancellationToken.None, progress);

        int[] narratorChunks = observer.ChunksOf(NarratorRole(observer));
        return new FallbackScenario(ready, edge, phonon, observer, narratorChunks, fallbackAudio);
    }

    /// <summary>
    /// Reads the frozen commit facts at the moment they exist. The snapshot is readable before the
    /// run, and the per-chunk records must be taken at the last stage the run reports, because a
    /// completed conversion removes its work tree.
    /// </summary>
    private sealed class RunObserver
    {
        private readonly ReadyWorkflow _ready;
        private readonly List<(string Role, int Index, string Text)> _plan = [];

        public RunObserver(ReadyWorkflow ready)
        {
            _ready = ready;
            Progress = new InlineProgress(report =>
            {
                if (report.Stage != "finalized")
                {
                    ReadPlan();
                    return;
                }
                ReadPlan();
                Capture();
            });
        }

        public Dictionary<int, JsonElement> Records { get; } = [];

        public InlineProgress Progress { get; }

        public string[] Roles => [.. _plan.OrderBy(item => item.Index).Select(item => item.Role)];

        public string[] Texts => [.. _plan.OrderBy(item => item.Index).Select(item => SpeechText.ForProvider(item.Text))];

        /// <summary>The role key the frozen assignments give the fixture's narrator voice.</summary>
        public string NarratorRole { get; private set; } = string.Empty;

        /// <summary>Every chunk index the frozen snapshot plans text for.</summary>
        public int[] ChunksOf(string role) =>
            [.. _plan.Where(item => item.Role == role).Select(item => item.Index).Order()];

        /// <summary>
        /// Measures the first fallback chunk's committed audio. It must run while the work tree
        /// exists, because a completed conversion removes it.
        /// </summary>
        public NativeAudioInfo? MeasureFallback()
        {
            int[] chunks = ChunksOf(NarratorRole ?? string.Empty);
            return chunks.Length == 0
                ? null
                : NativeAudio.Measure(
                    _ready.Tree.NativeAudio($"chunk-{chunks[0]:D6}", "wav"),
                    ScriptedProviderDescriptions.WavFormat);
        }

        /// <summary>
        /// Takes the frozen plan once the run has written its checkpoint. The snapshot is durable
        /// for the whole run and then removed with the work tree, so the plan and the per-chunk
        /// records are read from the live tree rather than after the conversion completed.
        /// </summary>
        private void ReadPlan()
        {
            if (_plan.Count > 0 || !File.Exists(_ready.Tree.Snapshot))
                return;
            JsonNode snapshot = ConversionTestSupport.ReadNode(_ready.Tree.Snapshot)!;
            _plan.AddRange(snapshot["chunks"]!.AsArray()
                .Select(chunk => (
                    chunk!["role"]!.GetValue<string>(),
                    chunk["index"]!.GetValue<int>(),
                    chunk["text"]!.GetValue<string>())));
            NarratorRole = snapshot["assignments"]!.AsArray()
                .Single(assignment => assignment!["voice_id"]!.GetValue<string>() == ReadyBook.NarratorVoice)!
                ["role"]!.GetValue<string>();
        }

        private void Capture()
        {
            if (!Directory.Exists(_ready.Tree.Native))
                return;
            foreach (string path in Directory.GetFiles(_ready.Tree.Native, "chunk-*.json"))
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement chunk = document.RootElement.GetProperty("chunk").Clone();
                Records[chunk.GetProperty("chunk_index").GetInt32()] = chunk;
            }
        }
    }

    private static ScriptedProvider NarratorRefusingEdge()
    {
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        return new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId == ReadyBook.NarratorVoice)
                {
                    throw new TtsFailedException(
                        "The Edge service is unreachable.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return writeMp3(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
    }

    private static ScriptedProvider FallbackProvider() => new(
        ScriptedProviderDescriptions.OfflineVoices(
            (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
            (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
        ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), declaredSamples: 2400),
        ScriptedProviderDescriptions.Wav);

    /// <summary>The first recovery entry a fallback voice committed, or null while none exists.</summary>
    private static JsonNode? FallbackEntry(ReadyWorkflow ready)
    {
        try
        {
            return ConversionTestSupport.ReadNode(ready.Tree.Recovery)?["chunks"]?.AsArray()
                .FirstOrDefault(entry => entry?["provider"]?.GetValue<string>() == WavProviderId);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string NarratorRole(RunObserver observer) => observer.NarratorRole;

    private static string[] NativeFiles(ReadyWorkflow ready) =>
        Directory.Exists(ready.Tree.Native) ? Directory.GetFiles(ready.Tree.Native) : [];

    private static string ProviderOf(JsonElement record) => record.GetProperty("provider").GetString()!;

    private static string VoiceIdOf(JsonElement record) => record.GetProperty("voice_id").GetString()!;

    private static string ContainerOf(JsonElement record) =>
        record.GetProperty("format").GetProperty("container").GetString()!;
}
