using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Catalog normalization at the provider seam: a real fixture worker returns raw
/// edge-tts-shaped voices and the provider maps them onto the normalized record — provider
/// "edge", en-US→US / en-GB→UK with unknown accents preserved, metadata gender, no age,
/// provenance, and group names never read as accents.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EdgeCatalogTests
{
    internal static EdgeProviderOptions Options(string mode)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory($"edge-{mode}");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        return new EdgeProviderOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "edge_fixture_worker.py"),
            WorkerArguments = $"--mode {mode}",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
            ConfiguredConcurrency = 5,
        };
    }

    [Fact]
    public void Catalog_normalizes_raw_edge_voices_over_real_ipc()
    {
        var provider = new EdgeProvider(Options("catalog-ok"));
        EdgeCatalogResult catalog = provider.Catalog(CancellationToken.None);

        Assert.Equal("fixture-edge-tts 1.0", catalog.SourceRevision);
        Assert.False(catalog.IsStale);
        Assert.True(catalog.RetrievedAt <= DateTimeOffset.Now);
        Assert.Equal(6, catalog.Records.Count);
        Assert.All(catalog.Records, record => Assert.Equal("edge", record.Reference.Provider));

        VoiceCatalogRecord aria = ById(catalog, "en-US-AriaNeural");
        Assert.True(aria.BuiltIn);
        Assert.Equal(VoiceGender.Female, aria.Gender);
        Assert.Equal(VoiceAccent.Us, aria.Accent);
        Assert.True(aria.Available);
        Assert.Null(aria.ProblemReason);
        Assert.Contains("Aria", aria.DisplayName, StringComparison.Ordinal);
        Assert.Equal("fixture-edge-tts 1.0", aria.SourceRevision);

        VoiceCatalogRecord ryan = ById(catalog, "en-GB-RyanNeural");
        Assert.Equal(VoiceAccent.Uk, ryan.Accent);
        Assert.Equal(VoiceGender.Male, ryan.Gender);

        // An English locale that is not en-US/en-GB stays accent-unknown, never guessed.
        Assert.Equal(VoiceAccent.Unknown, ById(catalog, "en-AU-NatashaNeural").Accent);

        // A non-English voice whose group name is "Characters" keeps accent unknown: a catalog
        // group name is not an accent, and gender comes from metadata only.
        VoiceCatalogRecord katja = ById(catalog, "de-DE-KatjaNeural");
        Assert.Equal(VoiceAccent.Unknown, katja.Accent);
        Assert.Equal(VoiceGender.Female, katja.Gender);

        // Metadata without a gender stays unknown; the display name is never mined.
        Assert.Equal(VoiceGender.Unknown, ById(catalog, "xx-XX-NoGenderNeural").Gender);

        // A deprecated service status blocks new use with a visible reason.
        VoiceCatalogRecord sonia = ById(catalog, "en-GB-SoniaNeural");
        Assert.False(sonia.Available);
        Assert.Contains("Deprecated", sonia.ProblemReason, StringComparison.Ordinal);
    }

    private static VoiceCatalogRecord ById(EdgeCatalogResult catalog, string voiceId) =>
        catalog.Records.Single(record => record.Reference.VoiceId == voiceId);
}
