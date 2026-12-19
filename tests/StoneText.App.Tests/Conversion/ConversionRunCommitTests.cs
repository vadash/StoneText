using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Audio;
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
/// The synthesis commit seam: a committed callback failure happens after the native audio, record,
/// and recovery entry are already consistent, so the run reports the failure without rolling back
/// the committed chunk.
/// </summary>
public sealed class ConversionRunCommitTests
{
    [Fact]
    public async Task A_committed_callback_that_throws_fails_the_run_without_undoing_the_commit()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("run-commit-callback");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        const string conversionId = "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f";
        ConversionWorkTree tree = new ConversionWorkspace(dataRoot).CreateConversionTree(conversionId);
        SynthesisChunk chunk = ChapterPartPlannerTests.Chunk(0, 0, 100);
        var chunks = new[] { chunk };
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor("voice-narrator"),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var registry = new TtsProviderRegistry([provider]);
        SynthesisIdentity identity = SynthesisIdentity.Capture(
            new Dictionary<string, string>(StringComparer.Ordinal) { [EdgeProvider.ProviderId] = "fixture-catalog-1" },
            registry,
            [EdgeProvider.ProviderId]);
        var voices = new Dictionary<string, VoiceReference>(StringComparer.Ordinal)
        {
            ["narrator"] = new VoiceReference(EdgeProvider.ProviderId, "voice-narrator"),
        };
        var recovery = new ConversionRecoveryLedger(tree.Recovery, conversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var run = new ConversionRun(
            registry,
            chunks,
            [],
            voices,
            new FallbackPlan(new Dictionary<string, VoiceReference>(StringComparer.Ordinal)),
            tree,
            recovery,
            identity,
            _ => identity,
            cancellation,
            committed: _ => throw new InvalidOperationException("The commit observer failed."));

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(() => run.RunAsync());

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal("chunk-000000", failure.ChunkId);
        Assert.Contains("commit observer failed", failure.Reason, StringComparison.OrdinalIgnoreCase);

        string audioPath = tree.NativeAudio("chunk-000000", "mp3");
        string recordPath = tree.NativeRecord("chunk-000000");
        Assert.True(File.Exists(audioPath));
        Assert.True(File.Exists(recordPath));
        Assert.Empty(Directory.GetFiles(tree.Native, "*.tmp"));
        using JsonDocument recoveryDocument = JsonDocument.Parse(File.ReadAllBytes(tree.Recovery));
        JsonElement recorded = Assert.Single(recoveryDocument.RootElement.GetProperty("chunks").EnumerateArray());
        string contentHash = ConversionTestSupport.Sha256OfFile(audioPath);
        Assert.Equal("chunk-000000", recorded.GetProperty("chunk_id").GetString());
        Assert.Equal(contentHash, recorded.GetProperty("content_sha256").GetString());
        using JsonDocument recordDocument = JsonDocument.Parse(File.ReadAllBytes(recordPath));
        Assert.Equal(
            contentHash,
            recordDocument.RootElement.GetProperty("chunk").GetProperty("content_sha256").GetString());
        JsonElement recordedFailure = recoveryDocument.RootElement.GetProperty("failure");
        Assert.Equal("synthesis", recordedFailure.GetProperty("stage").GetString());
        Assert.Contains(
            "commit observer failed",
            recordedFailure.GetProperty("reason").GetString(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_fresh_commit_measures_and_persists_the_chunk_loudness_in_its_record()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("run-commit-loudness");
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor("voice-narrator"),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        using var cancellation = new CancellationTokenSource();
        (ConversionRun run, ConversionWorkTree tree, _) = SingleChunkRun(
            caseDirectory,
            provider,
            EdgeProvider.ProviderId,
            new ToneSampleDecoder(amplitude: 0.25),
            cancellation);

        IReadOnlyList<CommittedChunk> committed = await run.RunAsync();

        Assert.Single(committed);
        using JsonDocument recoveryDocument = JsonDocument.Parse(File.ReadAllBytes(tree.Recovery));
        JsonElement recorded = Assert.Single(recoveryDocument.RootElement.GetProperty("chunks").EnumerateArray());
        AssertLoudness(recorded, activeRms: -15.05, peak: -12.04, activeSeconds: 1.0);
        string recordPath = tree.NativeRecord("chunk-000000");
        using JsonDocument recordDocument = JsonDocument.Parse(File.ReadAllBytes(recordPath));
        JsonElement record = recordDocument.RootElement.GetProperty("chunk");
        AssertLoudness(record, activeRms: -15.05, peak: -12.04, activeSeconds: 1.0);
    }

    [Fact]
    public async Task Resume_preserves_recorded_loudness_without_decoding_the_reused_chunks()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("run-resume-loudness");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string recoveryPath = ready.Tree.Recovery;
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        JsonArray entries = recovery["chunks"]!.AsArray();
        entries[0]!["active_rms_dbfs"] = -30.0;
        entries[0]!["peak_dbfs"] = -20.0;
        entries[0]!["active_duration_seconds"] = 1.25;
        entries[1]!["active_rms_dbfs"] = -12.0;
        entries[1]!["peak_dbfs"] = -2.0;
        entries[1]!["active_duration_seconds"] = 0.75;
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        var decoder = new CountingSampleDecoder();
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, sampleDecoder: decoder);
        using var completed = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));
        await reopened.ResumeConversionAsync(CancellationToken.None, completed.AtFinalized)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(8, decoder.Calls);
        JsonNode final = ConversionTestSupport.ReadNode(ConversionWorkTree.Open(completed.CopyRoot).Recovery);
        JsonNode[] finalEntries = [.. final["chunks"]!.AsArray().Select(entry => entry!)];
        JsonNode first = finalEntries.Single(entry => entry["chunk_id"]!.GetValue<string>() == "chunk-000000");
        Assert.Equal(-30.0, first["active_rms_dbfs"]!.GetValue<double>());
        Assert.Equal(-20.0, first["peak_dbfs"]!.GetValue<double>());
        Assert.Equal(1.25, first["active_duration_seconds"]!.GetValue<double>());
        JsonNode second = finalEntries.Single(entry => entry["chunk_id"]!.GetValue<string>() == "chunk-000001");
        Assert.Equal(-12.0, second["active_rms_dbfs"]!.GetValue<double>());
        Assert.Equal(-2.0, second["peak_dbfs"]!.GetValue<double>());
        Assert.Equal(0.75, second["active_duration_seconds"]!.GetValue<double>());
    }

    [Fact]
    public async Task Keeping_the_first_pop_attempt_still_measures_loudness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("run-pop-loudness");
        const int frames = 24000;
        byte[] popWav = ConversionTestSupport.WavFrames(frames);
        BitConverter.GetBytes((short)30000).CopyTo(popWav, 44 + ((frames / 2) * sizeof(short)));
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogForProvider(ScriptedProviderDescriptions.WavProviderId, "voice-narrator"),
            (request, _, _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, popWav);
                return ScriptedProvider.WavResult(request, frames);
            },
            ScriptedProviderDescriptions.Wav);
        int keptPops = 0;
        using var cancellation = new CancellationTokenSource();
        (ConversionRun run, ConversionWorkTree tree, _) = SingleChunkRun(
            caseDirectory,
            provider,
            ScriptedProviderDescriptions.WavProviderId,
            new WavPcmSampleDecoder(),
            cancellation,
            popKept: _ => Interlocked.Increment(ref keptPops));

        await run.RunAsync();

        Assert.Equal(1, keptPops);
        using JsonDocument recoveryDocument = JsonDocument.Parse(File.ReadAllBytes(tree.Recovery));
        JsonElement recorded = Assert.Single(recoveryDocument.RootElement.GetProperty("chunks").EnumerateArray());
        Assert.True(recorded.TryGetProperty("active_rms_dbfs", out JsonElement rms));
        Assert.Equal(JsonValueKind.Number, rms.ValueKind);
        Assert.True(recorded.TryGetProperty("peak_dbfs", out JsonElement peak));
        Assert.InRange(peak.GetDouble(), -0.9, -0.6);
        Assert.True(recorded.TryGetProperty("active_duration_seconds", out JsonElement duration));
        Assert.Equal(1 / 24000.0, duration.GetDouble(), 7);
    }

    [Fact]
    public void A_recovery_chunk_recorded_before_loudness_loads_with_null_measurements()
    {
        const string historical = """{"chunk_id":"chunk-000000","chunk_index":0,"input_fingerprint":"fp","provider":"edge","voice_id":"voice-narrator","profile":"profile","runtime_revision":"runtime","relative_native_path":"native/chunk-000000.mp3","content_sha256":"sha","format":{"container":"mp3","sample_rate_hz":24000,"channels":1,"target_bitrate_bps":96000},"duration_seconds":1.0}""";

        RecoveryChunk? chunk = JsonSerializer.Deserialize<RecoveryChunk>(historical, ConversionJson.Options);

        Assert.NotNull(chunk);
        Assert.Null(chunk.ActiveRmsDbfs);
        Assert.Null(chunk.PeakDbfs);
        Assert.Null(chunk.ActiveDurationSeconds);
    }

    private static (ConversionRun Run, ConversionWorkTree Tree, SynthesisIdentity Identity) SingleChunkRun(
        string caseDirectory,
        ITtsProvider provider,
        string providerId,
        ISampleDecoder? sampleDecoder,
        CancellationTokenSource cancellation,
        Action<string>? popKept = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        const string conversionId = "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f";
        ConversionWorkTree tree = new ConversionWorkspace(dataRoot).CreateConversionTree(conversionId);
        SynthesisChunk chunk = ChapterPartPlannerTests.Chunk(0, 0, 100);
        var registry = new TtsProviderRegistry([provider]);
        SynthesisIdentity identity = SynthesisIdentity.Capture(
            new Dictionary<string, string>(StringComparer.Ordinal) { [providerId] = "fixture-catalog-1" },
            registry,
            [providerId]);
        var voices = new Dictionary<string, VoiceReference>(StringComparer.Ordinal)
        {
            ["narrator"] = new VoiceReference(providerId, "voice-narrator"),
        };
        var recovery = new ConversionRecoveryLedger(tree.Recovery, conversionId, "snapshot-sha");
        var run = new ConversionRun(
            registry,
            [chunk],
            [],
            voices,
            new FallbackPlan(new Dictionary<string, VoiceReference>(StringComparer.Ordinal)),
            tree,
            recovery,
            identity,
            _ => identity,
            cancellation,
            sampleDecoder: sampleDecoder,
            popKept: popKept);
        return (run, tree, identity);
    }

    private static void AssertLoudness(
        JsonElement entry, double activeRms, double peak, double activeSeconds)
    {
        Assert.True(entry.TryGetProperty("active_rms_dbfs", out JsonElement recordedRms));
        Assert.InRange(recordedRms.GetDouble(), activeRms - 0.15, activeRms + 0.15);
        Assert.True(entry.TryGetProperty("peak_dbfs", out JsonElement recordedPeak));
        Assert.InRange(recordedPeak.GetDouble(), peak - 0.15, peak + 0.15);
        Assert.True(entry.TryGetProperty("active_duration_seconds", out JsonElement recordedDuration));
        Assert.InRange(recordedDuration.GetDouble(), activeSeconds - 0.05, activeSeconds + 0.05);
    }

    private sealed class ToneSampleDecoder(double amplitude) : ISampleDecoder
    {
        private const int Rate = 48000;
        private const double Frequency = 1000.0;

        public DecodedSamples Decode(string path, CancellationToken cancellation)
        {
            var samples = new short[Rate];
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = (short)Math.Round(
                    amplitude * 32767.0 * Math.Sin(2.0 * Math.PI * Frequency * index / Rate));
            }
            return new DecodedSamples(samples, Rate);
        }
    }

    private sealed class CountingSampleDecoder : ISampleDecoder
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public DecodedSamples Decode(string path, CancellationToken cancellation)
        {
            Interlocked.Increment(ref _calls);
            return new DecodedSamples(new short[SilentSampleDecoder.SampleRateHz], SilentSampleDecoder.SampleRateHz);
        }
    }
}
