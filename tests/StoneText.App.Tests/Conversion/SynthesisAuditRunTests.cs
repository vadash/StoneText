using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Text;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The post-synthesis Whisper audit over a real run: mode selection sends only the chunks the
/// mode names, the GPU handoff releases TTS workers before transcription and disposes the
/// transcriber before regeneration, a regenerated take that passes replaces the committed chunk
/// everywhere, and when every take fails the lowest-WER take is kept with a named warning.
/// </summary>
public sealed class SynthesisAuditRunTests
{
    private const string LongChapter =
        "The lighthouse keeper climbed the narrow winding stairs before dawn and lit the great "
        + "lamp above the harbour while fishing boats still moved slowly through the fog toward the open sea.";

    private const int WavHeaderBytes = 44;

    [Fact]
    public async Task Off_mode_never_invokes_the_transcriber_even_for_a_pop_retried_edge_rate_chunk()
    {
        var events = new List<string>();
        int calls = 0;
        ScriptedProvider provider = WavProvider(
            request =>
            {
                byte[] audio = Interlocked.Increment(ref calls) == 1
                    ? PopWav()
                    : SpeechWav(FramesFor(request.Text, 7.0), MarkerFor(request));
                return Write(request, audio);
            },
            events);
        var transcriber = new RecordingTranscriber(events, (_, _, _) => "anything");
        int creates = 0;
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("audit-off"),
            provider,
            outputPolicy: Policy("off"),
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder(),
            bookBuilder: LongBook,
            analysisFactory: _ => ConversionTestSupport.AnalysisFor("[]", "[]"),
            createSynthesisTranscriber: () =>
            {
                creates++;
                return transcriber;
            });

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(0, creates);
        Assert.Empty(transcriber.AudioPaths);
    }

    [Fact]
    public async Task Flagged_mode_sends_nothing_when_every_chunk_is_clean_at_a_normal_rate()
    {
        ScriptedProvider provider = WavProvider(
            request => Write(request, SpeechWav(FramesFor(request.Text, 15.0), MarkerFor(request))),
            []);
        var transcriber = new RecordingTranscriber([], (_, _, _) => "anything");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("audit-flagged-clean"),
            provider,
            outputPolicy: Policy("flagged"),
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder(),
            bookBuilder: LongBook,
            analysisFactory: _ => ConversionTestSupport.AnalysisFor("[]", "[]"),
            createSynthesisTranscriber: () => transcriber);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Empty(transcriber.AudioPaths);
    }

    [Fact]
    public async Task Flagged_mode_sends_edge_rate_chunks_to_whisper()
    {
        ScriptedProvider provider = WavProvider(
            request => Write(request, SpeechWav(FramesFor(request.Text, 7.0), MarkerFor(request))),
            []);
        var transcriber = new RecordingTranscriber([], null);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("audit-flagged-edge"),
            provider,
            outputPolicy: Policy("flagged"),
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder(),
            bookBuilder: LongBook,
            analysisFactory: _ => ConversionTestSupport.AnalysisFor("[]", "[]"),
            createSynthesisTranscriber: () => transcriber);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.True(transcriber.AudioPaths.Count >= 2, "both chunks speak at the flagged edge rate of 7 chars/s");
    }

    [Fact]
    public async Task Flagged_mode_sends_a_pop_retried_chunk_even_at_a_normal_rate()
    {
        int calls = 0;
        ScriptedProvider provider = WavProvider(
            request =>
            {
                byte[] audio = Interlocked.Increment(ref calls) == 1
                    ? PopWav()
                    : SpeechWav(FramesFor(request.Text, 15.0), MarkerFor(request));
                return Write(request, audio);
            },
            []);
        var transcriber = new RecordingTranscriber([], null);
        ReadyWorkflow ready = OpenLongBook(
            "audit-flagged-pop", provider, Policy("flagged"), () => transcriber);
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        string retriedChunk = capture.ChunkIdsByText[provider.Requests[0].Text];
        Assert.Contains(transcriber.AudioPaths, path =>
            Path.GetFileName(path).Contains(retriedChunk, StringComparison.Ordinal));
        Assert.DoesNotContain(transcriber.AudioPaths, path =>
            !Path.GetFileName(path).Contains(retriedChunk, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Local_mode_regenerates_a_failing_chunk_behind_the_gpu_handoff_and_commits_the_new_take()
    {
        var events = new List<string>();
        var written = new Dictionary<string, byte[]>();
        ScriptedProvider provider = WavProvider(
            request =>
            {
                byte[] audio = SpeechWav(FramesFor(request.Text, 15.0), MarkerFor(request));
                lock (written)
                    written[$"{request.TextHash}:{request.AttemptIndex}"] = audio;
                events.Add($"synth:{request.AttemptIndex}");
                return Write(request, audio);
            },
            events);
        var transcriber = new RecordingTranscriber(
            events,
            (chunkId, call, expected) => call == 1 && IsNarration(expected)
                ? Truncated(expected, 0.40)
                : expected);
        ReadyWorkflow ready = OpenLongBook(
            "audit-local-regen", provider, Policy("local"), () => transcriber);
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Empty(status.AuditKeptChunks);

        string narrationId = capture.ChunkIdsByText[
            SpeechText.ForProvider(LongChapter)];
        string narrationHash = capture.HashesByChunkId[narrationId];
        byte[] regenerated = written[$"{capture.TextHashByChunkId[narrationId]}:1"];
        Assert.Equal(ConversionTestSupport.Sha256Of(regenerated), narrationHash);

        int firstTranscribe = events.FindIndex(entry => entry.StartsWith("transcribe:", StringComparison.Ordinal));
        int firstRelease = events.IndexOf("release");
        int dispose = events.IndexOf("dispose");
        int regenSynth = events.FindIndex(entry => entry == "synth:1");
        int releaseAfterRegen = events.LastIndexOf("release");
        int secondTranscribe = events.FindLastIndex(entry => entry.StartsWith("transcribe:", StringComparison.Ordinal));
        Assert.True(firstRelease >= 0 && firstRelease < firstTranscribe,
            "TTS workers are released before Whisper opens");
        Assert.True(dispose > firstTranscribe && dispose < regenSynth,
            "the transcriber is disposed before regeneration starts");
        Assert.True(regenSynth < releaseAfterRegen && releaseAfterRegen < secondTranscribe,
            "TTS workers are released again before the regenerated take is re-audited");
    }

    [Fact]
    public async Task Local_mode_keeps_the_lowest_wer_take_after_two_failed_retries_and_warns_by_chapter_and_chunk()
    {
        var written = new Dictionary<string, byte[]>();
        ScriptedProvider provider = WavProvider(
            request =>
            {
                byte[] audio = SpeechWav(FramesFor(request.Text, 15.0), MarkerFor(request));
                lock (written)
                    written[$"{request.TextHash}:{request.AttemptIndex}"] = audio;
                return Write(request, audio);
            },
            []);
        var transcriber = new RecordingTranscriber(
            [],
            (chunkId, call, expected) => !IsNarration(expected)
                ? expected
                : Truncated(expected, call switch { 1 => 0.40, 2 => 0.65, _ => 0.50 }));
        ReadyWorkflow ready = OpenLongBook(
            "audit-local-cap", provider, Policy("local"), () => transcriber);
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        string narrationId = capture.ChunkIdsByText[SpeechText.ForProvider(LongChapter)];
        string narrationHash = capture.HashesByChunkId[narrationId];
        byte[] lowestWerTake = written[$"{capture.TextHashByChunkId[narrationId]}:1"];
        Assert.Equal(ConversionTestSupport.Sha256Of(lowestWerTake), narrationHash);

        TtsSynthesisRequest[] narrationAttempts =
            [.. provider.Requests.Where(request => request.Text == SpeechText.ForProvider(LongChapter))];
        Assert.Equal([0, 1, 2], narrationAttempts.Select(request => request.AttemptIndex).ToArray());

        Assert.Single(status.AuditKeptChunks);
        Assert.Contains(narrationId, status.AuditKeptChunks[0], StringComparison.Ordinal);
        Assert.Contains("Chapter 1", status.AuditKeptChunks[0], StringComparison.Ordinal);
        Assert.Contains(narrationId, status.StageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Audit_regeneration_where_assigned_and_fallback_both_fail_keeps_the_original_take()
    {
        var written = new Dictionary<string, byte[]>();
        var edge = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (IsNarration(request.Text) && request.AttemptIndex >= 1)
                {
                    throw new TtsFailedException(
                        "The Edge service is unreachable.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                double charsPerSecond = IsNarration(request.Text) ? 25.0 : 15.0;
                int mp3Frames = Math.Max(
                    2,
                    (int)Math.Round(FramesFor(request.Text, charsPerSecond) / 576.0));
                byte[] audio = ConversionTestSupport.NativeFrames(mp3Frames);
                audio[10] = (byte)(request.AttemptIndex + 1);
                lock (written)
                    written[$"{request.TextHash}:{request.AttemptIndex}"] = audio;
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, audio);
                return ScriptedProvider.Result(request, mp3Frames);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) => throw new TtsFailedException(
                "The offline voice module exited.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.Synthesis),
            ScriptedProviderDescriptions.Wav);
        var transcriber = new RecordingTranscriber(
            [],
            (chunkId, call, expected) => IsNarration(expected) ? Truncated(expected, 0.40) : expected);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("audit-regen-both-fail"),
            edge,
            outputPolicy: Policy("flagged"),
            requestedConcurrency: 1,
            extraProviders: [phonon],
            sampleDecoder: new Mp3FrameToneDecoder(),
            bookBuilder: LongBook,
            analysisFactory: _ => ConversionTestSupport.AnalysisFor("[]", "[]"),
            createSynthesisTranscriber: () => transcriber);
        var capture = new RunCapture(ready);

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.Progress);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        string narrationId = capture.ChunkIdsByText[SpeechText.ForProvider(LongChapter)];
        string narrationHash = capture.HashesByChunkId[narrationId];
        byte[] original = written[$"{capture.TextHashByChunkId[narrationId]}:0"];
        Assert.Equal(ConversionTestSupport.Sha256Of(original), narrationHash);
        TtsSynthesisRequest[] narrationAttempts =
            [.. edge.Requests.Where(request => request.Text == SpeechText.ForProvider(LongChapter))];
        Assert.Equal([0, 1, 2, 3, 4], narrationAttempts.Select(request => request.AttemptIndex).ToArray());
        Assert.NotEmpty(phonon.Requests);
        Assert.Single(status.AuditKeptChunks);
        Assert.Contains(narrationId, status.AuditKeptChunks[0], StringComparison.Ordinal);
        Assert.Contains("Chapter 1", status.AuditKeptChunks[0], StringComparison.Ordinal);
        Assert.Contains(narrationId, status.StageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Audit_retry_after_best_staged_pop_commit_advances_past_all_consumed_attempts()
    {
        ScriptedProvider provider = WavProvider(
            request =>
            {
                byte[] audio = IsNarration(request.Text) && request.AttemptIndex < 3
                    ? PopWav()
                    : SpeechWav(FramesFor(request.Text, 15.0), MarkerFor(request));
                return Write(request, audio);
            },
            []);
        var transcriber = new RecordingTranscriber(
            [],
            (chunkId, call, expected) => call == 1 && IsNarration(expected)
                ? Truncated(expected, 0.40)
                : expected);
        ReadyWorkflow ready = OpenLongBook(
            "audit-after-best-staged", provider, Policy("flagged"), () => transcriber);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        TtsSynthesisRequest[] narrationAttempts =
            [.. provider.Requests.Where(request => request.Text == SpeechText.ForProvider(LongChapter))];
        Assert.Equal([0, 1, 2, 3], narrationAttempts.Select(request => request.AttemptIndex).ToArray());
    }

    [Fact]
    public async Task Local_mode_skips_online_provider_chunks()
    {
        TtsProviderDescription onlineWav = ScriptedProviderDescriptions.Wav with
        {
            ProviderId = "online-wav",
            OnlineRequired = true,
            Device = null,
            Policy = TtsProviderPolicy.None,
        };
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogForProvider(
                "online-wav", ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            (request, _, _) =>
                Write(request, SpeechWav(FramesFor(request.Text, 15.0), MarkerFor(request))),
            onlineWav);
        var transcriber = new RecordingTranscriber([], null);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("audit-local-online"),
            provider,
            outputPolicy: Policy("local"),
            requestedConcurrency: 1,
            voiceProvider: "online-wav",
            sampleDecoder: new WavPcmSampleDecoder(),
            bookBuilder: LongBook,
            analysisFactory: _ => ConversionTestSupport.AnalysisFor("[]", "[]"),
            createSynthesisTranscriber: () => transcriber);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Empty(transcriber.AudioPaths);
    }

    private static OutputPolicy Policy(string mode) =>
        OutputPolicy.Create(48000, 7, 200, 600, verifySynthesis: mode);

    private static EpubBuilder LongBook(EpubBuilder builder) =>
        builder.AddChapter("Text/ch01.xhtml", LongChapter).SetSpineOrder("Text/ch01.xhtml");

    private static ReadyWorkflow OpenLongBook(
        string caseName,
        ScriptedProvider provider,
        OutputPolicy policy,
        Func<ISynthesisTranscriber> createTranscriber) =>
        ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory(caseName),
            provider,
            outputPolicy: policy,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId,
            sampleDecoder: new WavPcmSampleDecoder(),
            bookBuilder: LongBook,
            analysisFactory: _ => ConversionTestSupport.AnalysisFor("[]", "[]"),
            createSynthesisTranscriber: createTranscriber);

    private static bool IsNarration(string expected) =>
        expected.StartsWith("The lighthouse keeper", StringComparison.Ordinal);

    /// <summary>The first <paramref name="fraction"/> of the expected words: a transcript that
    /// drops the rest, so its word error rate is the dropped fraction.</summary>
    private static string Truncated(string expected, double fraction)
    {
        IReadOnlyList<string> words = TranscriptAudit.NormalizeWords(expected);
        int keep = Math.Max(1, (int)Math.Round(words.Count * fraction));
        return string.Join(" ", words.Take(keep));
    }

    private static int FramesFor(string text, double charsPerSecond)
    {
        int speakable = text.Count(char.IsLetterOrDigit);
        return Math.Max(2400, (int)Math.Round(speakable * 24000.0 / charsPerSecond));
    }

    private static short MarkerFor(TtsSynthesisRequest request) =>
        (short)(1000 + 700 * request.AttemptIndex);

    private static TtsSynthesisResult Write(TtsSynthesisRequest request, byte[] audio)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
        File.WriteAllBytes(request.DestinationPath, audio);
        return ScriptedProvider.WavResult(request, (audio.Length - WavHeaderBytes) / 2);
    }

    private static ScriptedProvider WavProvider(
        Func<TtsSynthesisRequest, TtsSynthesisResult> synthesize,
        List<string> events) =>
        new(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Female),
                (ReadyBook.TomVoice, VoiceGender.Male),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, _, cancellation) => synthesize(request),
            ScriptedProviderDescriptions.Wav,
            released: () =>
            {
                lock (events)
                    events.Add("release");
            });

    /// <summary>A one-second speech-like tone with one full-scale transient halfway: the pop
    /// defect at the only sample the pop detector reads as a pop.</summary>
    private static byte[] PopWav()
    {
        byte[] audio = SpeechWav(24000, 0);
        BitConverter.GetBytes((short)30000).CopyTo(audio, WavHeaderBytes + 12000 * sizeof(short));
        return audio;
    }

    /// <summary>A speech-like tone WAV of the given sample count; the marker sample at the start
    /// makes each attempt's bytes distinct without becoming a pop.</summary>
    private static byte[] SpeechWav(int frames, short marker)
    {
        byte[] audio = ConversionTestSupport.WavFrames(frames);
        for (int index = 0; index < frames; index++)
        {
            short value = (short)Math.Round(1000 * Math.Sin(2.0 * Math.PI * 1000.0 * index / 24000.0));
            BitConverter.GetBytes(value).CopyTo(audio, WavHeaderBytes + index * sizeof(short));
        }
        if (marker != 0 && frames > 0)
            BitConverter.GetBytes(marker).CopyTo(audio, WavHeaderBytes);
        return audio;
    }

    /// <summary>A decoder that returns a clean tone whose length follows the MP3 frame count,
    /// so the speaking rate the commit gate measures matches the rate the scripted Edge voice
    /// spoke at.</summary>
    private sealed class Mp3FrameToneDecoder : ISampleDecoder
    {
        public DecodedSamples Decode(string path, CancellationToken cancellation)
        {
            int frames = Math.Max(1, File.ReadAllBytes(path).Length / ConversionTestSupport.NativeFrameBytes);
            int count = frames * 576;
            var samples = new short[count];
            for (int index = 0; index < count; index++)
                samples[index] = (short)Math.Round(4096 * Math.Sin(2.0 * Math.PI * 1000.0 * index / 24000.0));
            return new DecodedSamples(samples, 24000);
        }
    }

    /// <summary>
    /// A transcriber that answers from the frozen snapshot's expected text: the pass-through
    /// transcript is the chunk's own speech form, and a script may truncate it per chunk and call.
/// </summary>
    private sealed class RecordingTranscriber(
        List<string> events,
        Func<string, int, string, string>? script) : ISynthesisTranscriber
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, int> _callsByChunk = [];
        private Dictionary<string, string>? _expectedByChunk;

        public List<string> AudioPaths { get; } = [];

        public Task<string> TranscribeAsync(string audioPath, CancellationToken cancellation)
        {
            string chunkId = System.Text.RegularExpressions.Regex.Match(
                Path.GetFileName(audioPath), "chunk-[0-9]+").Value;
            lock (_gate)
            {
                AudioPaths.Add(audioPath);
                events.Add($"transcribe:{chunkId}");
                _expectedByChunk ??= ExpectedByChunk(audioPath);
                string expected = _expectedByChunk[chunkId];
                int call = _callsByChunk.TryGetValue(chunkId, out int seen) ? seen + 1 : 1;
                _callsByChunk[chunkId] = call;
                return Task.FromResult(script?.Invoke(chunkId, call, expected) ?? expected);
            }
        }

        public void Dispose()
        {
            lock (events)
                events.Add("dispose");
        }

        private static Dictionary<string, string> ExpectedByChunk(string audioPath)
        {
            // audioPath is <tree>/native/<chunk>.wav; the snapshot sits beside the native folder.
            string treeRoot = Directory.GetParent(Path.GetDirectoryName(audioPath)!)!.FullName;
            JsonNode snapshot = ConversionTestSupport.ReadNode(Path.Combine(treeRoot, "snapshot.json"))!;
            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonNode? chunk in snapshot["chunks"]!.AsArray())
            {
                expected[chunk!["chunk_id"]!.GetValue<string>()] =
                    SpeechText.ForProvider(chunk["text"]!.GetValue<string>());
            }
            return expected;
        }
    }

    /// <summary>
/// The frozen chunk identities and committed hashes, captured at the finalized report while
/// the work tree still exists.
/// </summary>
    private sealed class RunCapture
    {
        public RunCapture(ReadyWorkflow ready) => Progress = new InlineProgress(report =>
        {
            if (report.Stage != "finalized" || !Directory.Exists(ready.Tree.Native))
                return;
            JsonNode snapshot = ConversionTestSupport.ReadNode(ready.Tree.Snapshot)!;
            foreach (JsonNode? chunk in snapshot["chunks"]!.AsArray())
            {
                string text = SpeechText.ForProvider(chunk!["text"]!.GetValue<string>());
                string chunkId = chunk["chunk_id"]!.GetValue<string>();
                ChunkIdsByText.TryAdd(text, chunkId);
                TextHashByChunkId[chunkId] = chunk["text_sha256"]!.GetValue<string>();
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

        public Dictionary<string, string> TextHashByChunkId { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> HashesByChunkId { get; } = new(StringComparer.Ordinal);

        public IProgress<ConversionProgress> Progress { get; }
    }
}
