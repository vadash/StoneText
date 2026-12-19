using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The chunk pipeline follows the container its provider declares. A PCM WAV provider commits
/// <c>.wav</c> native audio and records no bitrate, an MP3 provider keeps committing
/// <c>.mp3</c> audio exactly as before, a container the measurer does not know fails visibly
/// instead of being guessed at, and a measured duration that contradicts the provider's report
/// commits nothing for either container.
/// </summary>
public sealed class NativeContainerConversionTests
{
    private static TimeSpan Wait => TimeSpan.FromSeconds(20);

    [Fact]
    public async Task A_wav_provider_commits_wav_chunks_with_no_bitrate_and_exports_them()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-wav");
        var provider = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), declaredSamples: 2400),
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId);
        string[] audio = [];
        NativeAudioInfo? measured = null;
        JsonElement record = default;
        var progress = new InlineProgress(report =>
        {
            if (report.Stage != "finalized")
                return;
            string[] native = Directory.GetFiles(ready.Tree.Native);
            audio = native.Where(path => Path.GetExtension(path) != ".json").ToArray();
            measured = NativeAudio.Measure(
                native.Single(path => Path.GetFileName(path) == "chunk-000000.wav"),
                ScriptedProviderDescriptions.WavFormat);
            record = JsonDocument.Parse(
                File.ReadAllText(ready.Tree.NativeRecord("chunk-000000"))).RootElement;
        });

        await ready.Workflow.StartConversionAsync(CancellationToken.None, progress);

        Assert.Equal(
            Enumerable.Range(0, 10).Select(index => $"chunk-{index:D6}.wav").Order(StringComparer.Ordinal).ToArray(),
            audio.Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(audio, path => Path.GetExtension(path) == ".mp3");

        Assert.NotNull(measured);
        Assert.Equal("wav", measured!.Container);
        Assert.Null(measured.TargetBitrateBps);
        Assert.Equal(0.1, measured.DurationSeconds, 6);

        JsonElement format = record.GetProperty("chunk").GetProperty("format");
        Assert.Equal("wav", format.GetProperty("container").GetString());
        Assert.Equal(24000, format.GetProperty("sample_rate_hz").GetInt32());
        Assert.Equal(JsonValueKind.Null, format.GetProperty("target_bitrate_bps").ValueKind);
        Assert.Equal(
            "native/chunk-000000.wav",
            record.GetProperty("chunk").GetProperty("relative_native_path").GetString());

        // The conversion completed, so the exported parts were cut from the committed WAV chunks.
        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(2, ConversionTestSupport.PartFiles(ready).Length);
    }

    [Fact]
    public async Task A_wav_chunk_whose_measured_duration_contradicts_the_report_commits_nothing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-wav-duration");
        var provider = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, _, _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.WavFrames(2400));
                // 2400 frames are 0.1 s; the reply claims half a second.
                return ScriptedProvider.WavResult(request, samples: 12000);
            },
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Contains("measures", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(ready.Tree.Native));
    }

    [Fact]
    public async Task A_container_the_measurer_does_not_know_fails_visibly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-unknown-container");
        var unknown = new TtsProviderDescription(
            "odd", OnlineRequired: false, ChunkLimitCharacters: 2000,
            NativeFormat: new TtsAudioFormat("flac", 24000, 1, bitsPerSample: 16),
            Device: null,
            RuntimeRevision: "fixture-runtime",
            UsableConcurrency: 1, SupportedControls: [], Available: true, AvailabilityReason: null,
            Policy: TtsProviderPolicy.None);
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogForProvider("odd", ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            (request, _, _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.NativeFrames(2));
                return new TtsSynthesisResult(
                    request.Voice, request.DestinationPath, unknown.NativeFormat, 0.048);
            },
            unknown);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: 1, voiceProvider: "odd");

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Contains("cannot be measured", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("mp3, wav", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(ready.Tree.Native));
    }

    [Fact]
    public async Task An_mp3_provider_still_commits_mp3_only()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-mp3-only");
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor(ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), declaredFrames: 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, requestedConcurrency: 1);
        string[] audio = [];
        var progress = new InlineProgress(report =>
        {
            if (report.Stage == "finalized")
                audio = Directory.GetFiles(ready.Tree.Native);
        });

        await ready.Workflow.StartConversionAsync(CancellationToken.None, progress);

        Assert.Equal(10, audio.Count(path => Path.GetExtension(path) == ".mp3"));
        Assert.DoesNotContain(audio, path => Path.GetExtension(path) == ".wav");
        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
    }

    [Fact]
    public async Task The_snapshot_holds_one_section_for_each_participating_provider_only()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-two-providers");
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor(ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), declaredFrames: 2));
        // A third provider is held by the workflow but assigned no voice, so it synthesizes
        // nothing: the snapshot must record only the providers the cast actually uses.
        var spare = new ScriptedProvider(
            ConversionTestSupport.CatalogForProvider("spare", "unused-voice"),
            ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), 2400),
            ScriptedProviderDescriptions.Wav with { ProviderId = "spare" });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: 1, extraProviders: [spare]);
        byte[]? atCheckpoint = null;
        var progress = new InlineProgress(report =>
        {
            if (report.Stage == "synthesizing")
                atCheckpoint = File.ReadAllBytes(ready.Tree.Snapshot);
        });

        await ready.Workflow.StartConversionAsync(CancellationToken.None, progress);

        Assert.NotNull(atCheckpoint);
        using JsonDocument snapshot = JsonDocument.Parse(atCheckpoint!);
        JsonElement providers = snapshot.RootElement.GetProperty("synthesis").GetProperty("providers");
        // The Edge provider speaks every speaking role; the offline provider holds the two fixed
        // fallback rows, so both participate and the unassigned provider does not.
        Assert.Equal(
            [EdgeProvider.ProviderId, ScriptedProviderDescriptions.WavProviderId],
            providers.EnumerateArray().Select(section => section.GetProperty("provider_id").GetString()!).ToArray());
        JsonElement section = providers.EnumerateArray().First();
        Assert.Equal(EdgeProvider.ProviderId, section.GetProperty("provider_id").GetString());
        JsonElement native = section.GetProperty("native_format");
        Assert.Equal("mp3", native.GetProperty("container").GetString());
        Assert.Equal(24000, native.GetProperty("sample_rate_hz").GetInt32());
        Assert.Equal(1, native.GetProperty("channels").GetInt32());
        Assert.Equal(96000, native.GetProperty("target_bitrate_bps").GetInt32());
        Assert.Equal(
            EdgeProvider.ChunkLimitCharacters,
            section.GetProperty("chunk_limit_characters").GetInt32());
        // The held provider that was assigned no voice was never asked to write anything.
        Assert.Empty(spare.Requests);
    }

    [Fact]
    public async Task A_wav_resume_reuses_committed_wav_chunks_and_ignores_a_provider_that_never_participated()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-wav-resume");
        ReadyWorkflow ready = await InterruptWavAsync(caseDirectory, commits: 2);
        string native = ready.Tree.Native;
        byte[] chunk0 = File.ReadAllBytes(Path.Combine(native, "chunk-000000.wav"));
        DateTime chunk0Written = File.GetLastWriteTimeUtc(Path.Combine(native, "chunk-000000.wav"));

        var resumeProvider = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), 2400),
            ScriptedProviderDescriptions.Wav);
        // An Edge provider is wired but holds no voice of this conversion: its absent section must
        // not block the resume of a book it never touches.
        var edge = new ScriptedProvider(
            ConversionTestSupport.CatalogFor("unused-voice"),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(
            ready.DataRoot,
            resumeProvider,
            requestedConcurrency: 1,
            extraProviders: [edge],
            encoder: new ScriptedOpusEncoder());
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-wav-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized)
            .WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(8, resumeProvider.Requests.Count);
        Assert.Empty(edge.Requests);
        string completedNative = ConversionWorkTree.Open(completed.CopyRoot).Native;
        Assert.Equal(chunk0, File.ReadAllBytes(Path.Combine(completedNative, "chunk-000000.wav")));
        Assert.Equal(chunk0Written, File.GetLastWriteTimeUtc(Path.Combine(completedNative, "chunk-000000.wav")));
        Assert.Equal(10, Directory.GetFiles(completedNative, "*.wav").Length);
        Assert.Empty(Directory.GetFiles(completedNative, "*.mp3"));
    }

    [Fact]
    public async Task A_record_that_disagrees_with_its_wav_file_is_not_reused()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-wav-repair");
        ReadyWorkflow ready = await InterruptWavAsync(caseDirectory, commits: 2);
        string native = ready.Tree.Native;
        // The record claims 0.1 s, but the file on disk holds a whole second of samples: the pair
        // disagrees, so the chunk is dropped rather than reused.
        File.WriteAllBytes(Path.Combine(native, "chunk-000000.wav"), ConversionTestSupport.WavFrames(24000));
        byte[] survivor = File.ReadAllBytes(Path.Combine(native, "chunk-000001.wav"));

        var provider = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), 2400),
            ScriptedProviderDescriptions.Wav);
        BookWorkflow reopened = ReadyWorkflow.Open(
            ready.DataRoot, provider, requestedConcurrency: 1, encoder: new ScriptedOpusEncoder());
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-wav-repair"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized)
            .WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(9, provider.Requests.Count);
        Assert.Contains(provider.Requests, request => request.DestinationPath.Contains("chunk-000000", StringComparison.Ordinal));
        string completedNative = ConversionWorkTree.Open(completed.CopyRoot).Native;
        Assert.Equal(survivor, File.ReadAllBytes(Path.Combine(completedNative, "chunk-000001.wav")));
        Assert.Equal(0.1, ConversionTestSupport.MeasuredDuration(
            Path.Combine(completedNative, "chunk-000000.wav"), ScriptedProviderDescriptions.WavFormat), 6);
    }

    /// <summary>Interrupts a WAV conversion after exactly the given number of commits.</summary>
    private static async Task<ReadyWorkflow> InterruptWavAsync(string caseDirectory, int commits)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var provider = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) > commits)
                {
                    Assert.True(
                        release.Task.Wait(TimeSpan.FromSeconds(20), CancellationToken.None),
                        "The interrupt gate was never released.");
                    cancellation.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("A cancelled request never completes.");
                }
                return ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), 2400)(
                    request, settings, CancellationToken.None);
            },
            ScriptedProviderDescriptions.Wav);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) =>
            {
                Assert.True(
                    release.Task.Wait(TimeSpan.FromSeconds(20), cancellation),
                    "The interrupt gate was never released.");
                return ScriptedOpusEncoder.WritePart(request, 0.1);
            },
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            encoder: encoder);
        var progressed = new CollectingProgress(report =>
            report.Stage == "synthesizing" && report.CompletedChunks >= commits);
        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None, progressed);
        try
        {
            bool committed = await Task.WhenAny(progressed.Signalled, Task.Delay(TimeSpan.FromSeconds(20)))
                == progressed.Signalled;
            Assert.True(committed, $"{commits} WAV chunks never committed before the interrupt timeout.");
            ready.Workflow.CancelConversion();
        }
        finally
        {
            release.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(commits, ready.Workflow.ReadSnapshot().Conversion.CompletedChunks);
        return ready;
    }
}
