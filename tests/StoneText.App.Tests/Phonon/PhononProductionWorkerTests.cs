using System.Diagnostics;
using System.Text;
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
/// real child writes a WAV whose header the provider measures, that the pinned catalogue normalizes
/// to the English voices casting may use, and that the three runtime failures ptts can report map
/// onto the categories the workflow acts on. Nothing is copied from the cache into a mutable
/// location except the small catalogue a failure case rewrites.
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
    public void The_pinned_catalogue_yields_twenty_five_gendered_english_voices()
    {
        string runtime = PhononRuntimeFixture.RuntimeDirectory;
        PhononProvider provider = Provider(runtime);

        var elapsed = Stopwatch.StartNew();
        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        elapsed.Stop();
        _output.WriteLine($"catalog read took {elapsed.ElapsedMilliseconds} ms with {catalog.Records.Count} records");

        Assert.Equal(25, catalog.Records.Count);
        Assert.All(catalog.Records, record => Assert.Equal("phonon", record.Reference.Provider));

        var us = catalog.Records.Where(record => record.Accent == VoiceAccent.Us).ToList();
        var uk = catalog.Records.Where(record => record.Accent == VoiceAccent.Uk).ToList();
        Assert.Equal(12, us.Count);
        Assert.Equal(6, us.Count(record => record.Gender == VoiceGender.Female));
        Assert.Equal(6, us.Count(record => record.Gender == VoiceGender.Male));
        Assert.Equal(13, uk.Count);
        Assert.Equal(7, uk.Count(record => record.Gender == VoiceGender.Female));
        Assert.Equal(6, uk.Count(record => record.Gender == VoiceGender.Male));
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
    public void A_missing_model_directory_is_provider_unavailable()
    {
        // The runtime folder holds only the real pinned executable, so the absent checkpoint is the
        // single explanation for the rejection.
        string scratch = WorkPaths.NewCaseDirectory("phonon-model-missing-runtime");
        File.Copy(PhononRuntimeFixture.ExecutablePath, Path.Combine(scratch, "ptts.exe"));
        PhononProviderOptions options = Options(PhononRuntimeFixture.RuntimeDirectory) with
        {
            Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, scratch),
        };
        var provider = new PhononProvider(options);
        string destination = Destination("phonon-model-missing", "chunk.wav");

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("phonon", FirstEnglishVoiceId()), "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains("model.q8.gguf", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void A_catalogued_voice_without_its_asset_is_provider_unavailable()
    {
        // A scratch catalogue names a ghost voice whose .safetensors the runtime does not hold; the
        // executable and the checkpoint are the real pinned ones.
        string runtime = PhononRuntimeFixture.RuntimeDirectory;
        string caseDirectory = WorkPaths.NewCaseDirectory("phonon-ghost-catalog");
        string catalog = Path.Combine(caseDirectory, "voices.jsonl");
        File.WriteAllText(
            catalog,
            PhononCatalogTests.Row("ghost-voice", "en", "en-us", "female") + "\n",
            new UTF8Encoding(false));
        var provider = new PhononProvider(Options(runtime) with { CatalogFileName = catalog });
        string destination = Destination("phonon-ghost", "chunk.wav");

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("phonon", "ghost-voice"), "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains("ghost-voice", failure.Message, StringComparison.Ordinal);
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
