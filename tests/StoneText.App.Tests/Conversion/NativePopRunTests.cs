using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Text;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The commit gate's native pop check over a real run: a chunk whose audio carries an isolated
/// full-scale transient is synthesized once more with the same voice and commits the second
/// attempt, while a chunk that pops twice keeps its first attempt and warns by chunk id without
/// stopping the run.
/// </summary>
public sealed class NativePopRunTests
{
    private const int PopFrames = 24000;

    /// <summary>The canonical RIFF/WAVE header the test fixture writes before the sample data.</summary>
    private const int WavHeaderBytes = 44;

    /// <summary>The pop sits halfway through the one-second chunk: 0.5 s.</summary>
    private const int PopSample = PopFrames / 2;

    [Fact]
    public async Task A_chunk_that_carries_a_native_pop_is_regenerated_once_with_the_same_voice()
    {
        byte[] popping = PopWav();
        byte[] clean = ConversionTestSupport.WavFrames(PopFrames);
        ScriptedProvider provider = PopProvider((_, call) => call == 1 ? popping : clean);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-regenerate"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder());
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        // The regeneration fixed the chunk, so nothing is reported as kept.
        Assert.Empty(status.PopKeptChunks);

        // Ten chunks plus one regeneration. Both chapters carry the same heading title, so the
        // popped chunk's three requests with that text are its attempt pair plus the second
        // chapter's heading.
        Assert.Equal(11, provider.Requests.Count);
        string regenerated = provider.Requests[0].Text;
        TtsSynthesisRequest[] attempts = [.. provider.Requests.Where(request => request.Text == regenerated)];
        Assert.Equal(3, attempts.Length);
        Assert.Equal(attempts[0].Voice, attempts[1].Voice);
        Assert.Equal([0, 1, 0], attempts.Select(request => request.AttemptIndex).ToArray());
        string expectedAnchors = Path.Combine(ready.Tree.Root, "anchors");
        Assert.All(
            provider.Requests,
            request =>
            {
                Assert.Equal(expectedAnchors, request.AnchorDirectory);
                Assert.Equal(capture.TextHashesByText[request.Text], request.TextHash);
            });
        Assert.All(
            provider.Requests.Where(request => request.Text != regenerated),
            request => Assert.Single(provider.Requests, other => other.Text == request.Text));

        string chunkId = capture.ChunkIdsByText[regenerated];
        Assert.Equal(ConversionTestSupport.Sha256Of(clean), capture.HashesByChunkId[chunkId]);
    }

    [Fact]
    public async Task A_second_native_pop_keeps_the_first_attempt_and_warns_by_chunk()
    {
        // The two attempts differ in one quiet marker sample, so the committed file proves which
        // attempt the run kept while both still carry the same full-scale transient.
        byte[] first = PopWav(marker: 1000);
        byte[] second = PopWav(marker: 1500);
        byte[] clean = ConversionTestSupport.WavFrames(PopFrames);
        ScriptedProvider provider = PopProvider(
            (_, call) => call switch { 1 => first, 2 => second, _ => clean });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-double"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder());
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);

        // One regeneration only: the second pop never triggers another attempt.
        Assert.Equal(11, provider.Requests.Count);
        string regenerated = provider.Requests[0].Text;
        Assert.Equal(3, provider.Requests.Count(request => request.Text == regenerated));

        string chunkId = capture.ChunkIdsByText[regenerated];
        Assert.Equal(ConversionTestSupport.Sha256Of(first), capture.HashesByChunkId[chunkId]);
        Assert.NotEqual(ConversionTestSupport.Sha256Of(second), capture.HashesByChunkId[chunkId]);
        Assert.Equal([chunkId], status.PopKeptChunks);
        Assert.Contains(chunkId, status.StageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transient_retry_of_a_pop_regeneration_uses_the_next_attempt_index()
    {
        byte[] popping = PopWav();
        byte[] clean = ConversionTestSupport.WavFrames(PopFrames);
        ScriptedProvider provider = PopProvider(
            (_, call) => call switch
            {
                1 => popping,
                2 => throw new TtsFailedException(
                    "The voice service was unavailable.",
                    TtsFailureKind.WorkerReported,
                    TtsFailureCategory.ProviderUnavailable),
                _ => clean,
            },
            retryable: true);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-regen-retry"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder());
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(12, provider.Requests.Count);
        string regenerated = provider.Requests[0].Text;
        TtsSynthesisRequest[] firstThree = [.. provider.Requests.Take(3)];
        Assert.All(firstThree, request => Assert.Equal(regenerated, request.Text));
        Assert.Equal([0, 1, 2], firstThree.Select(request => request.AttemptIndex).ToArray());
        Assert.All(firstThree, request => Assert.Equal(firstThree[0].TextHash, request.TextHash));
        string chunkId = capture.ChunkIdsByText[regenerated];
        Assert.Equal(ConversionTestSupport.Sha256Of(clean), capture.HashesByChunkId[chunkId]);
        Assert.Empty(status.PopKeptChunks);
    }

    [Fact]
    public async Task A_pop_after_a_transient_retry_regenerates_at_the_next_attempt_index()
    {
        byte[] popping = PopWav();
        byte[] clean = ConversionTestSupport.WavFrames(PopFrames);
        ScriptedProvider provider = PopProvider(
            (_, call) => call switch
            {
                1 => throw new TtsFailedException(
                    "The voice service was unavailable.",
                    TtsFailureKind.WorkerReported,
                    TtsFailureCategory.ProviderUnavailable),
                2 => popping,
                _ => clean,
            },
            retryable: true);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-after-retry"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder());
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(12, provider.Requests.Count);
        string regenerated = provider.Requests[0].Text;
        TtsSynthesisRequest[] firstThree = [.. provider.Requests.Take(3)];
        Assert.All(firstThree, request => Assert.Equal(regenerated, request.Text));
        Assert.Equal([0, 1, 2], firstThree.Select(request => request.AttemptIndex).ToArray());
        Assert.All(firstThree, request => Assert.Equal(firstThree[0].TextHash, request.TextHash));
        string chunkId = capture.ChunkIdsByText[regenerated];
        Assert.Equal(ConversionTestSupport.Sha256Of(clean), capture.HashesByChunkId[chunkId]);
        Assert.Empty(status.PopKeptChunks);
    }

    [Fact]
    public async Task A_fallback_voice_after_a_failed_retry_starts_at_attempt_zero()
    {
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (request.Voice.VoiceId == ReadyBook.NarratorVoice)
                {
                    throw new TtsFailedException(
                        "The Edge service closed the connection.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return writeMp3(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, _, _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.WavFrames(PopFrames));
                return ScriptedProvider.WavResult(request, PopFrames);
            },
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-attempt-zero"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon]);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        TtsSynthesisRequest[] narrator = [.. edge.Requests.Where(
            request => request.Voice.VoiceId == ReadyBook.NarratorVoice)];
        Assert.Equal([0, 1, 2, 3], narrator.Select(request => request.AttemptIndex).ToArray());
        Assert.NotEmpty(phonon.Requests);
        Assert.All(phonon.Requests, request => Assert.Equal(0, request.AttemptIndex));
    }

    [Fact]
    public async Task A_regeneration_that_throws_keeps_the_first_attempt_and_reports_the_kept_pop()
    {
        byte[] first = PopWav(marker: 1000);
        byte[] clean = ConversionTestSupport.WavFrames(PopFrames);
        string? regenerated = null;
        ScriptedProvider provider = PopProvider((request, call) =>
        {
            if (call == 2)
            {
                regenerated = request.Text;
                return first;
            }
            if (call == 3)
            {
                throw new TtsFailedException(
                    "The regeneration service was unavailable.",
                    TtsFailureKind.WorkerReported,
                    TtsFailureCategory.ProviderUnavailable);
            }
            return clean;
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-retry-failure"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder());
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(11, provider.Requests.Count);
        Assert.NotNull(regenerated);
        string chunkId = capture.ChunkIdsByText[regenerated];
        Assert.Equal("chunk-000001", chunkId);
        Assert.Equal(ConversionTestSupport.Sha256Of(first), capture.HashesByChunkId[chunkId]);
        Assert.Equal([chunkId], status.PopKeptChunks);
        Assert.Contains(chunkId, status.StageText, StringComparison.Ordinal);
        Assert.Empty(capture.TemporaryFiles);
    }

    [Fact]
    public async Task A_decoder_runner_failure_is_no_pop_evidence_and_the_chunk_commits_without_regeneration()
    {
        byte[] clean = ConversionTestSupport.WavFrames(PopFrames);
        ScriptedProvider provider = PopProvider((_, _) => clean);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-decoder-failure"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new ThrowingOpusSampleDecoder());

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(10, provider.Requests.Count);
        Assert.Empty(status.PopKeptChunks);
    }

    /// <summary>A one-second pop-carrying WAV: silence plus one sample at the pop threshold.</summary>
    private static byte[] PopWav(short marker = 0)
    {
        byte[] audio = ConversionTestSupport.WavFrames(PopFrames);
        WriteSample(audio, PopSample, 30000);
        if (marker != 0)
            WriteSample(audio, 0, marker);
        return audio;
    }

    private static void WriteSample(byte[] audio, int index, short value) =>
        BitConverter.GetBytes(value).CopyTo(audio, WavHeaderBytes + (index * sizeof(short)));

    /// <summary>
    /// A WAV provider whose catalog names the fixture's voices, so the ready cast speaks through
    /// it and the pop gate decodes real WAV audio.
    /// </summary>
    private static ScriptedProvider PopProvider(
        Func<TtsSynthesisRequest, int, byte[]> audioForCall,
        bool retryable = false)
    {
        TtsProviderDescription description = retryable
            ? ScriptedProviderDescriptions.Wav with
            {
                Policy = new TtsProviderPolicy(
                    FailureMayBeRetried: true, MayServeAsFallback: true, RequiresFallbackVoices: false),
            }
            : ScriptedProviderDescriptions.Wav;
        var calls = 0;
        return new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Female),
                (ReadyBook.TomVoice, VoiceGender.Male),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, _, _) =>
            {
                byte[] audio = audioForCall(request, Interlocked.Increment(ref calls));
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, audio);
                return ScriptedProvider.WavResult(request, PopFrames);
            },
            description);
    }

    /// <summary>
    /// The frozen plan and the committed chunk records, taken at the last report the work tree
    /// exists: a completed conversion removes it, so the facts must be read during the run.
    /// </summary>
    private sealed class RunCapture
    {
        public RunCapture(ReadyWorkflow ready) => Progress = new InlineProgress(report =>
        {
            if (report.Stage != "finalized" || !Directory.Exists(ready.Tree.Native))
                return;
            TemporaryFiles = Directory.GetFiles(ready.Tree.Native, "*.tmp");
            JsonNode snapshot = ConversionTestSupport.ReadNode(ready.Tree.Snapshot)!;
            foreach (JsonNode? chunk in snapshot["chunks"]!.AsArray())
            {
                // Both fixture chapters share one heading title; the first chunk owns that text,
                // which is the chunk the pop tests regenerate.
                string text = SpeechText.ForProvider(chunk!["text"]!.GetValue<string>());
                ChunkIdsByText.TryAdd(text, chunk["chunk_id"]!.GetValue<string>());
                TextHashesByText.TryAdd(text, chunk["text_sha256"]!.GetValue<string>());
            }
            foreach (string path in Directory.GetFiles(ready.Tree.Native, "chunk-*.json"))
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement entry = document.RootElement.GetProperty("chunk");
                HashesByChunkId[entry.GetProperty("chunk_id").GetString()!] =
                    entry.GetProperty("content_sha256").GetString()!;
            }
        });

        public Dictionary<string, string> ChunkIdsByText { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> TextHashesByText { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> HashesByChunkId { get; } = new(StringComparer.Ordinal);

        public string[] TemporaryFiles { get; private set; } = [];

        public IProgress<ConversionProgress> Progress { get; }
    }

    private sealed class ThrowingOpusSampleDecoder : ISampleDecoder
    {
        public DecodedSamples Decode(string path, CancellationToken cancellation) =>
            throw new OpusEncodingException("The bundled FFmpeg could not start.");
    }
}
