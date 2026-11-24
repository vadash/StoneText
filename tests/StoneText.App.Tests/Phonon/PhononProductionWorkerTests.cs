using System.Diagnostics;
using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The pinned ptts.exe running against the pinned checkpoint and catalogue, offline. Proves that a
/// real child writes a WAV whose header the provider measures, every catalogued voice has a shipped
/// asset, and unknown voices, cancellation, and deadlines reach the workflow with their intended
/// outcomes. The tests use the pinned runtime assets without copying or rewriting the catalogue.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class PhononProductionWorkerTests
{
    private readonly ITestOutputHelper _output;

    public PhononProductionWorkerTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void A_real_synthesis_writes_the_declared_wav_format()
    {
        string runtime = PhononRuntimeFixture.RuntimeDirectory;
        PhononProvider provider = Provider(runtime);
        string voiceId = FirstEnglishVoiceId();
        string destination = Destination("phonon-production", "chunk.wav");

        var elapsed = Stopwatch.StartNew();
        TtsSynthesisResult result = provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("phonon", voiceId), "The quick brown fox jumps over the lazy dog.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None);
        elapsed.Stop();
        _output.WriteLine($"synthesis with {voiceId} took {elapsed.ElapsedMilliseconds} ms");

        Assert.Equal(destination, result.OutputPath);
        Assert.Equal(voiceId, result.Voice.VoiceId);
        Assert.Equal("wav", result.Format.Container);
        Assert.Equal(24000, result.Format.SampleRateHz);
        Assert.Equal(1, result.Format.Channels);
        Assert.Equal(16, result.Format.BitsPerSample);
        Assert.Null(result.Format.TargetBitrateBps);
        Assert.True(result.DurationSeconds > 0, $"the header must state a positive duration, got {result.DurationSeconds}");

        // The result is the file: a second independent measurement must agree with the declared
        // duration, because the commit path measures the file itself.
        Assert.True(File.Exists(destination));
        Assert.Equal(result.DurationSeconds, MeasureDuration(destination), precision: 6);
    }

    [Fact]
    public void Every_catalogued_voice_has_a_shipped_asset()
    {
        string runtime = PhononRuntimeFixture.RuntimeDirectory;
        PhononProvider provider = Provider(runtime);

        var elapsed = Stopwatch.StartNew();
        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        elapsed.Stop();
        _output.WriteLine($"catalog read took {elapsed.ElapsedMilliseconds} ms with {catalog.Records.Count} records");

        Assert.NotEmpty(catalog.Records);
        Assert.All(catalog.Records, record => Assert.Equal("phonon", record.Reference.Provider));
        Assert.DoesNotContain(catalog.Records, record => record.Gender == VoiceGender.Unknown);

        // Every catalogued voice is castable: its asset ships with the runtime.
        foreach (VoiceCatalogRecord record in catalog.Records)
        {
            Assert.True(File.Exists(Path.Combine(runtime, "voices", record.Reference.VoiceId + ".safetensors")),
                $"the catalogue names {record.Reference.VoiceId} but the runtime has no asset for it");
        }
    }

    [Fact]
    public void An_unknown_voice_id_is_a_synthesis_failure()
    {
        // ptts rejects an unknown voice by name with no path in the message, so the classifier
        // cannot blame the asset; the voice simply was not there to synthesize with.
        PhononProvider provider = Provider(PhononRuntimeFixture.RuntimeDirectory);
        string destination = Destination("phonon-voice-missing", "chunk.wav");

        var elapsed = Stopwatch.StartNew();
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("phonon", "no-such-voice-id"), "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));
        elapsed.Stop();
        _output.WriteLine($"unknown voice took {elapsed.ElapsedMilliseconds} ms: {failure.Message}");

        Assert.Equal(TtsFailureCategory.Synthesis, failure.Category);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void A_cancelled_child_is_killed_and_surfaces_as_cancellation()
    {
        // The real child loads the checkpoint for about a second before it writes anything, so a
        // cancellation mid-load is the realistic case: the chunk must come back as cancellation,
        // not as a synthesis failure, and must leave no audio behind.
        PhononProvider provider = Provider(PhononRuntimeFixture.RuntimeDirectory);
        string destination = Destination("phonon-cancelled", "chunk.wav");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        var elapsed = Stopwatch.StartNew();
        try
        {
            provider.Synthesize(
                new TtsSynthesisRequest(
                    new VoiceReference("phonon", FirstEnglishVoiceId()),
                    "The quick brown fox jumps over the lazy dog.",
                    destination),
                TtsSynthesisSettings.Default,
                cancellation.Token);
            Assert.Fail("a cancelled synthesis must not report success");
        }
        catch (OperationCanceledException)
        {
            elapsed.Stop();
            _output.WriteLine($"cancellation surfaced after {elapsed.ElapsedMilliseconds} ms");
        }

        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(20), $"cancellation took {elapsed.ElapsedMilliseconds} ms");
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void A_chunk_that_outlives_its_deadline_is_a_named_synthesis_failure()
    {
        // The deadline is far shorter than the model load, so the child is killed while it is still
        // starting up; the expiry has to name itself instead of surfacing as a spawn or exit code.
        var provider = new PhononProvider(Options(PhononRuntimeFixture.RuntimeDirectory) with
        {
            Deadline = TimeSpan.FromMilliseconds(200),
        });
        string destination = Destination("phonon-deadline", "chunk.wav");

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("phonon", FirstEnglishVoiceId()), "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.Synthesis, failure.Category);
        Assert.Contains("deadline", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(destination));
    }

    private static PhononProviderOptions Options(string runtimeDirectory) => new()
    {
        Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, runtimeDirectory),
        LaunchPlan = ChildLaunchPlan.ForSynthesis(ProcessorTopology.Read(), 2),
        Deadline = TimeSpan.FromMinutes(3),
    };

    private static PhononProvider Provider(string runtimeDirectory) => new(Options(runtimeDirectory));

    /// <summary>The first catalogued English voice of a named gender, so the test never hard-codes an id.</summary>
    private static string FirstEnglishVoiceId() =>
        Provider(PhononRuntimeFixture.RuntimeDirectory).Catalog(CancellationToken.None).Records
            .First(record => record.Gender == VoiceGender.Female && record.Accent == VoiceAccent.Us)
            .Reference.VoiceId;

    private static double MeasureDuration(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int byteRate = bytes[28] | (bytes[29] << 8) | (bytes[30] << 16) | (bytes[31] << 24);
        return (bytes.Length - 44) / (double)byteRate;
    }

    private static string Destination(string label, string fileName) =>
        Path.Combine(WorkPaths.NewCaseDirectory(label), fileName);
}
