using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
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
public sealed class FallbackRunTests
{
    private static readonly string WavProviderId = ScriptedProviderDescriptions.WavProviderId;

    [Fact]
    public async Task A_retried_chunk_commits_edge_audio_and_no_role_switches()
    {
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        int edgeCalls = 0;
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref edgeCalls) == 1)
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

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        // Eight chunks, one failed first attempt, eight commits: the retry is the extra request.
        Assert.Equal(9, edge.Requests.Count);
        string retried = edge.Requests[0].Text;
        Assert.Equal(2, edge.Requests.Count(request => request.Text == retried));
        Assert.All(
            edge.Requests.Where(request => request.Text != retried),
            request => Assert.Single(edge.Requests, other => other.Text == request.Text));
        Assert.Empty(phonon.Requests);

        Assert.Equal(8, observer.Records.Count);
        Assert.All(observer.Records.Values, record => Assert.Equal(EdgeProvider.ProviderId, ProviderOf(record)));
        Assert.All(observer.Records.Values, record => Assert.Equal("mp3", ContainerOf(record)));
    }

    [Fact]
    public async Task A_role_whose_edge_attempts_both_fail_is_voiced_by_its_fallback_for_the_book()
    {
        FallbackScenario scenario = await RunFallbackAsync("fallback-switch");
        int[] narratorChunks = scenario.NarratorChunks;
        Assert.NotEmpty(narratorChunks);
        Assert.True(
            narratorChunks.Length > 1,
            "The scenario needs one retried chunk and at least one later chunk of the same role.");

        Assert.Equal(ConversionPhase.Completed, scenario.Ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(8, scenario.Observer.Records.Count);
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

        // Exactly one retry, on the chunk that failed, and no further Edge attempt for the role.
        TtsSynthesisRequest[] narratorRequests =
            [.. scenario.Edge.Requests.Where(request => request.Voice.VoiceId == ReadyBook.NarratorVoice)];
        Assert.Equal(2, narratorRequests.Length);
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
        int seeded = ConversionTestSupport.ReadNode(ready.Tree.Recovery)!["chunks"]!.AsArray().Count;
        Assert.True(seeded < interrupted.Texts.Length, $"The interrupt committed every chunk ({seeded}).");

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
    }

    [Theory]
    [InlineData(TtsFailureCategory.InvalidRequest)]
    [InlineData(TtsFailureCategory.VoiceUnusable)]
    [InlineData(TtsFailureCategory.LocalOutput)]
    public async Task A_refused_online_chunk_is_not_retried_and_does_not_fall_back(TtsFailureCategory category)
    {
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) => throw new TtsFailedException(
                "The Edge service refused the request.", TtsFailureKind.WorkerReported, category),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory($"fallback-refused-{category}"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(observer.Roles[0], failure.Role);
        Assert.Equal(category, failure.Category);
        Assert.Single(edge.Requests);
        Assert.Empty(phonon.Requests);
        Assert.Empty(NativeFiles(ready));
    }

    [Theory]
    [InlineData(TtsFailureCategory.InvalidRequest)]
    [InlineData(TtsFailureCategory.VoiceUnusable)]
    [InlineData(TtsFailureCategory.LocalOutput)]
    public async Task A_refused_chunk_that_wrote_partial_audio_leaves_no_temporary_file(TtsFailureCategory category)
    {
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.NativeFrames(1));
                throw new TtsFailedException(
                    "The Edge service refused the request.", TtsFailureKind.WorkerReported, category);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory($"fallback-partial-{category}"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);
        var observer = new RunObserver(ready);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress));

        Assert.Equal(category, failure.Category);
        Assert.Single(edge.Requests);
        Assert.Empty(phonon.Requests);
        Assert.Empty(Directory.GetFiles(ready.Tree.Native, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_chunk_whose_two_edge_attempts_write_then_fail_leaves_no_temporary_file_after_the_fallback()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("fallback-partial-switch");
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId != ReadyBook.NarratorVoice)
                    return writeMp3(request, settings, cancellation);
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.PartialFrames(2));
                throw new TtsFailedException(
                    "The Edge service dropped the response.",
                    TtsFailureKind.WorkerReported,
                    TtsFailureCategory.ProviderUnavailable);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, edge, requestedConcurrency: 1, extraProviders: [phonon]);
        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        var observer = new RunObserver(ready);

        await ready.Workflow.StartConversionAsync(
            CancellationToken.None, new TeeProgress(observer.Progress, retained.AtFinalized));

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        // Two attempts on the narrator voice, then the fallback voices every chunk of its role.
        Assert.Equal(2, edge.Requests.Count(request => request.Voice.VoiceId == ReadyBook.NarratorVoice));
        Assert.NotEmpty(phonon.Requests);
        // A completed conversion removes its work tree, so the copy taken at "finalized" carries
        // the files the run had on disk.
        Assert.Empty(Directory.GetFiles(retained.PathOf("native"), "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_offline_chunk_is_not_retried_and_never_reaches_edge()
    {
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) => throw new TtsFailedException(
                "The offline voice module exited.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.ProviderUnavailable),
            ScriptedProviderDescriptions.Wav);
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-offline"),
            phonon,
            requestedConcurrency: 1,
            extraProviders: [edge],
            voiceProvider: WavProviderId);
        var observer = new RunObserver(ready);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None, observer.Progress));

        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(observer.Roles[0], failure.Role);
        Assert.Single(phonon.Requests);
        Assert.Empty(edge.Requests);
        Assert.Empty(NativeFiles(ready));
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
        Assert.Equal(2, edge.Requests.Count);
        Assert.Single(phonon.Requests);
        Assert.Empty(NativeFiles(ready));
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

        public string[] Texts => [.. _plan.OrderBy(item => item.Index).Select(item => item.Text)];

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
