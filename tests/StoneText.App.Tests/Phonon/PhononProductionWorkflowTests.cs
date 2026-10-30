using System.Globalization;
using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The whole book path over the real pinned runtime: a ready book cast entirely to Phonon
/// synthesizes every chunk through a real ptts child, commits the WAV each child wrote, and exports
/// Ogg Opus parts with the bundled FFmpeg. The scripted proofs in
/// <see cref="PhononWorkflowTests"/> show the workflow obeys a provider's contract; this shows the
/// real provider satisfies it end to end, which no single-layer test can establish.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class PhononProductionWorkflowTests
{
    [Fact]
    public async Task A_book_cast_entirely_to_phonon_converts_offline_and_exports_opus()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("phonon-production-workflow");
        var provider = new PhononProvider(Options());
        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        Func<CastRole, string> voices = CastVoices(catalog);
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 2,
            voiceProvider: PhononProvider.ProviderId,
            voiceIds: voices,
            encoder: encoder);
        using var capture = new WorkTreeCapture(ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.AtFinalized)
            .WaitAsync(TimeSpan.FromMinutes(5));

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(status.TotalChunks, status.CompletedChunks);
        Assert.True(capture.Captured, "The run never reported finalized, so its work tree was not captured.");

        // Every committed chunk is the WAV a real child wrote: the declared profile, a positive
        // duration that a second measurement of the file agrees with, and the provider on record.
        ConversionWorkTree captured = ConversionWorkTree.Open(capture.CopyRoot);
        string[] records = Directory.GetFiles(captured.Native, "*.json");
        Assert.Equal(status.TotalChunks, records.Length);
        foreach (string record in records)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(record));
            JsonElement chunk = document.RootElement.GetProperty("chunk");
            Assert.Equal(PhononProvider.ProviderId, chunk.GetProperty("provider").GetString());
            JsonElement format = chunk.GetProperty("format");
            Assert.Equal("wav", format.GetProperty("container").GetString());
            Assert.Equal(24000, format.GetProperty("sample_rate_hz").GetInt32());
            Assert.Equal(1, format.GetProperty("channels").GetInt32());
            Assert.Equal(JsonValueKind.Null, format.GetProperty("target_bitrate_bps").ValueKind);

            double declared = chunk.GetProperty("duration_seconds").GetDouble();
            Assert.True(declared > 0, "a committed chunk stated no positive duration");
            string? native = captured.RecordedNativeAudio(chunk.GetProperty("relative_native_path").GetString()!);
            Assert.NotNull(native);
            Assert.Equal(".wav", Path.GetExtension(native));
            NativeAudioInfo measured = NativeWavAudio.Measure(native, PhononProvider.NativeFormat);
            Assert.Equal(declared, measured.DurationSeconds, precision: 6);
        }

        string[] parts = ConversionTestSupport.PartFiles(ready);
        Assert.NotEmpty(parts);
        string[] exported = Directory.GetFiles(ready.DataRoot, "*.opus", SearchOption.AllDirectories);
        Assert.Equal(parts.Length, exported.Length);
        Assert.All(exported, AssertProbedAsOpus);
    }

    /// <summary>
    /// One distinct catalogued English voice per fixture role, chosen at run time so the test never
    /// hard-codes an id the pinned bundle could rename: a US woman narrates, a US man speaks the
    /// unattributed passage, and a UK voice plays the character.
    /// </summary>
    private static Func<CastRole, string> CastVoices(TtsCatalogResult catalog)
    {
        static VoiceCatalogRecord Pick(
            IEnumerable<VoiceCatalogRecord> candidates, VoiceGender gender, string role) =>
            candidates.FirstOrDefault(record => record.Gender == gender)
            ?? throw new InvalidOperationException($"The pinned catalogue holds no {gender} {role} voice.");
        var us = catalog.Records.Where(record => record.Accent == VoiceAccent.Us);
        var uk = catalog.Records.Where(record => record.Accent == VoiceAccent.Uk);
        string narrator = Pick(us, VoiceGender.Female, "US").Reference.VoiceId;
        string unknown = Pick(us, VoiceGender.Male, "US").Reference.VoiceId;
        string character = Pick(uk, VoiceGender.Female, "UK").Reference.VoiceId;
        return role => role.Kind switch
        {
            CastRoleKind.Narrator => narrator,
            CastRoleKind.UnknownSpeaker => unknown,
            _ => character,
        };
    }

    private static void AssertProbedAsOpus(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            [
                "-hide_banner", "-v", "error",
                "-show_entries", "stream=codec_name,channels:format=format_name,duration",
                "-of", "json",
                path,
            ],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
        JsonElement stream = document.RootElement.GetProperty("streams")[0];
        Assert.Equal("opus", stream.GetProperty("codec_name").GetString());
        Assert.Equal(1, stream.GetProperty("channels").GetInt32());
        Assert.Contains("ogg", document.RootElement.GetProperty("format").GetProperty("format_name").GetString());
        string duration = document.RootElement.GetProperty("format").GetProperty("duration").GetString()!;
        Assert.True(double.Parse(duration, CultureInfo.InvariantCulture) > 0, $"the part states no duration: {duration}");
    }

    private static PhononProviderOptions Options() => new()
    {
        Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, PhononRuntimeFixture.RuntimeDirectory),
        LaunchPlan = ChildLaunchPlan.ForSynthesis(ProcessorTopology.Read(), 2),
        Deadline = TimeSpan.FromMinutes(3),
    };
}
