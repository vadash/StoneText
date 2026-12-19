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
/// The commit gate's native pop check over a real run: a chunk whose audio carries a pop or a
/// PCM quality defect is synthesized again with the same voice up to three attempts, a clean
/// take commits at once, and when every take is defective the least defective playable take
/// commits and warns by chunk id without stopping the run.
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
        byte[] clean = SpeechWav();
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
    public async Task A_clean_third_attempt_commits_without_a_kept_warning()
    {
        // The attempts differ in one quiet marker sample, so the committed file proves which
        // attempt the run kept while the first two still carry the same full-scale transient.
        byte[] first = PopWav(marker: 1000);
        byte[] second = PopWav(marker: 1500);
        byte[] clean = SpeechWav();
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

        // Best of three: both pops regenerate, and the clean third attempt commits at once.
        Assert.Equal(12, provider.Requests.Count);
        string regenerated = provider.Requests[0].Text;
        TtsSynthesisRequest[] firstThree = [.. provider.Requests.Take(3)];
        Assert.All(firstThree, request => Assert.Equal(regenerated, request.Text));
        Assert.Equal([0, 1, 2], firstThree.Select(request => request.AttemptIndex).ToArray());
        Assert.All(firstThree, request => Assert.Equal(firstThree[0].Voice, request.Voice));

        string chunkId = capture.ChunkIdsByText[regenerated];
        Assert.Equal(ConversionTestSupport.Sha256Of(clean), capture.HashesByChunkId[chunkId]);
        Assert.NotEqual(ConversionTestSupport.Sha256Of(first), capture.HashesByChunkId[chunkId]);
        Assert.NotEqual(ConversionTestSupport.Sha256Of(second), capture.HashesByChunkId[chunkId]);
        Assert.Empty(status.PopKeptChunks);
    }

    [Fact]
    public async Task When_every_attempt_is_defective_the_least_defective_take_commits_and_warns()
    {
        // Attempt zero carries a pop plus a DC offset, attempt one a pop only, and attempt two
        // a pop plus a DC offset again. The marker sample proves which file was committed.
        byte[] worstFirst = PopWav(marker: 1000, dcOffset: 1600, amplitude: 300);
        byte[] minor = PopWav(marker: 1500);
        byte[] worstLast = PopWav(marker: 2000, dcOffset: 1600, amplitude: 300);
        byte[] clean = SpeechWav();
        ScriptedProvider provider = PopProvider(
            (_, call) => call switch { 1 => worstFirst, 2 => minor, 3 => worstLast, _ => clean });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-best-of-three"),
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

        string chunkId = capture.ChunkIdsByText[regenerated];
        Assert.Equal(ConversionTestSupport.Sha256Of(minor), capture.HashesByChunkId[chunkId]);
        Assert.NotEqual(ConversionTestSupport.Sha256Of(worstFirst), capture.HashesByChunkId[chunkId]);
        Assert.NotEqual(ConversionTestSupport.Sha256Of(worstLast), capture.HashesByChunkId[chunkId]);
        Assert.Equal([chunkId], status.PopKeptChunks);
        Assert.Contains(chunkId, status.StageText, StringComparison.Ordinal);
        Assert.Empty(capture.TemporaryFiles);
    }

    [Fact]
    public async Task A_transient_retry_of_a_pop_regeneration_uses_the_next_attempt_index()
    {
        byte[] popping = PopWav();
        byte[] clean = SpeechWav();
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
        byte[] clean = SpeechWav();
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
    public async Task A_fallback_voiced_chunk_that_pops_twice_advances_the_fallback_attempt_index()
    {
        string? firstFallbackText = null;
        bool popSequenceFinished = false;
        var edge = new ScriptedProvider(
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
                int speakable = request.Text.Count(char.IsLetterOrDigit);
                int mp3Frames = Math.Max(2, (int)Math.Round(speakable * 24000.0 / 15.0 / 576.0));
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.NativeFrames(mp3Frames));
                return ScriptedProvider.Result(request, mp3Frames);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, _, _) =>
            {
                firstFallbackText ??= request.Text;
                bool regeneratingFirstFallback =
                    request.Text == firstFallbackText && !popSequenceFinished;
                byte[] audio = SpeechWav();
                if (regeneratingFirstFallback && request.AttemptIndex < 2)
                    audio = PopWav();
                else if (regeneratingFirstFallback)
                    popSequenceFinished = true;
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, audio);
                return ScriptedProvider.WavResult(request, PopFrames);
            },
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-pop-attempts"),
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon],
            sampleDecoder: new ContentSampleDecoder());

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        string regenerated = edge.Requests[0].Text;
        TtsSynthesisRequest[] narratorAttempts = [.. edge.Requests.Where(
            request => request.Text == regenerated && request.Voice.VoiceId == ReadyBook.NarratorVoice)];
        Assert.Equal([0, 1, 2, 3], narratorAttempts.Select(request => request.AttemptIndex).ToArray());
        TtsSynthesisRequest[] fallbackAttempts = [.. phonon.Requests.Where(
            request => request.Text == regenerated)];
        Assert.Equal(
            [0, 1, 2],
            fallbackAttempts.Take(3).Select(request => request.AttemptIndex).ToArray());
        Assert.Empty(status.PopKeptChunks);
    }

    [Fact]
    public async Task A_regeneration_that_throws_keeps_the_first_attempt_and_reports_the_kept_pop()
    {
        byte[] first = PopWav(marker: 1000);
        byte[] clean = SpeechWav();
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
    public async Task A_chunk_that_never_decodes_regenerates_three_times_and_then_fails()
    {
        byte[] clean = SpeechWav();
        ScriptedProvider provider = PopProvider((_, _) => clean);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-decoder-failure"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new ThrowingSampleDecoder());

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Equal(TtsFailureCategory.Synthesis, failure.Category);
        Assert.Contains("cannot be decoded", failure.Reason, StringComparison.Ordinal);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Failed, status.Phase);
        // Corrupt audio is never committed: the first chunk spends all three attempts on
        // undecodable takes and the run stops without touching the next chunk.
        Assert.Equal(3, provider.Requests.Count);
        Assert.Equal([0, 1, 2], provider.Requests.Select(request => request.AttemptIndex).ToArray());
        Assert.Empty(status.PopKeptChunks);
    }

    [Fact]
    public async Task A_decode_failure_retries_and_commits_a_later_playable_attempt()
    {
        byte[] clean = SpeechWav();
        ScriptedProvider provider = PopProvider((_, _) => clean);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("pop-decode-then-clean"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new FailOnceSampleDecoder());

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        // Ten chunks plus the one regeneration after the first undecodable take.
        Assert.Equal(11, provider.Requests.Count);
        Assert.Empty(status.PopKeptChunks);
    }

    /// <summary>
    /// A one-second pop-carrying WAV: a quiet speech-like tone plus one sample at the pop
    /// threshold. The tone sits below the pop detector's loud threshold and above the silence
    /// gate's floor, so the pop is the only defect a clean take carries.
    /// </summary>
    private static byte[] PopWav(short marker = 0, short dcOffset = 0, double amplitude = 1000)
    {
        byte[] audio = SpeechWav(marker, dcOffset, amplitude);
        WriteSample(audio, PopSample, 30000);
        return audio;
    }

    /// <summary>A one-second quiet speech-like tone WAV with no defect.</summary>
    private static byte[] SpeechWav(short marker = 0, short dcOffset = 0, double amplitude = 1000)
    {
        byte[] audio = ConversionTestSupport.WavFrames(PopFrames);
        for (int index = 0; index < PopFrames; index++)
        {
            short value = (short)Math.Round(
                dcOffset + (amplitude * Math.Sin(2.0 * Math.PI * 1000.0 * index / PopFrames)));
            WriteSample(audio, index, value);
        }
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

    /// <summary>A decoder that reads WAV samples from a WAV file and returns a clean tone sized
    /// to the MP3 frame count from an MP3 file, so the Edge chunks commit at a usable speaking
    /// rate while the fallback provider's WAV pops stay detectable.</summary>
    private sealed class ContentSampleDecoder : ISampleDecoder
    {
        public DecodedSamples Decode(string path, CancellationToken cancellation)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= WavHeaderBytes && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8))
            {
                int dataBytes = bytes.Length - WavHeaderBytes;
                short[] wavSamples = new short[dataBytes / sizeof(short)];
                if (dataBytes > 0)
                    Buffer.BlockCopy(bytes, WavHeaderBytes, wavSamples, 0, wavSamples.Length * sizeof(short));
                return new DecodedSamples(wavSamples, 24000);
            }
            int frames = Math.Max(1, bytes.Length / ConversionTestSupport.NativeFrameBytes);
            int count = frames * 576;
            var samples = new short[count];
            for (int index = 0; index < count; index++)
                samples[index] = (short)Math.Round(4096 * Math.Sin(2.0 * Math.PI * 1000.0 * index / 24000.0));
            return new DecodedSamples(samples, 24000);
        }
    }

    private sealed class ThrowingSampleDecoder : ISampleDecoder
    {
        public DecodedSamples Decode(string path, CancellationToken cancellation) =>
            throw new SampleDecodingException($"FFmpeg could not decode {Path.GetFileName(path)}.");
    }

    private sealed class FailOnceSampleDecoder : ISampleDecoder
    {
        private readonly WavPcmSampleDecoder _inner = new();
        private int _calls;

        public DecodedSamples Decode(string path, CancellationToken cancellation) =>
            Interlocked.Increment(ref _calls) == 1
                ? throw new SampleDecodingException($"FFmpeg could not decode {Path.GetFileName(path)}.")
                : _inner.Decode(path, cancellation);
    }
}
