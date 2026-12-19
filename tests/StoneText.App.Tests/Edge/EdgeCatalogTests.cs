using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Catalog normalization at the provider seam: a real fixture worker returns raw
/// edge-tts-shaped voices and the provider maps them onto the normalized record — provider
/// "edge", en-US→US / en-GB→UK with unknown accents preserved, metadata gender, no age,
/// provenance, and group names never read as accents. A refresh outage surfaces as a visible
/// typed failure, and a catalog read never carries a freshness verdict of its own.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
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
        using var provider = new EdgeProvider(Options("catalog-ok"));
        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);

        Assert.True(catalog.RetrievedAt <= DateTimeOffset.Now);
        Assert.All(catalog.Records, record => Assert.Equal("edge", record.Reference.Provider));

        VoiceCatalogRecord aria = ById(catalog, "en-US-AriaNeural");
        Assert.True(aria.BuiltIn);
        Assert.Equal(VoiceGender.Female, aria.Gender);
        Assert.Equal(VoiceAccent.Us, aria.Accent);
        Assert.True(aria.Available);
        Assert.Null(aria.ProblemReason);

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
        Assert.False(string.IsNullOrEmpty(sonia.ProblemReason));
    }

    [Fact]
    public void Catalog_outage_is_a_visible_typed_failure()
    {
        using var provider = new EdgeProvider(Options("catalog-outage"));
        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Catalog(CancellationToken.None));

        Assert.Equal(TtsFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains("voice list endpoint was unreachable", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_read_reports_the_same_records_and_availability()
    {
        using var provider = new EdgeProvider(Options("catalog-ok"));
        TtsCatalogResult first = provider.Catalog(CancellationToken.None);
        TtsCatalogResult second = provider.Catalog(CancellationToken.None);

        // Availability is the service's own statement per record: a re-read restates exactly
        // what the first read said, including the deprecated voice's reason, and never
        // re-certifies a record the service marked unusable.
        Assert.Equal(first.Records, second.Records);
        Assert.All(second.Records, record => Assert.Equal("edge", record.Reference.Provider));
        Assert.False(ById(second, "en-GB-SoniaNeural").Available);
        Assert.False(string.IsNullOrEmpty(ById(second, "en-GB-SoniaNeural").ProblemReason));
    }

    [Fact]
    public void Plain_and_multilingual_personas_get_distinct_display_names()
    {
        using var provider = new EdgeProvider(Options("catalog-personas"));
        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);

        VoiceCatalogRecord plain = ById(catalog, "en-US-AvaNeural");
        VoiceCatalogRecord multilingual = ById(catalog, "en-US-AvaMultilingualNeural");
        Assert.Equal("Ava", plain.DisplayName);
        Assert.Equal("Ava (Multilingual)", multilingual.DisplayName);
        Assert.NotEqual(plain.DisplayName, multilingual.DisplayName);

        // The mark comes from the ShortName marker: the plain persona stays unmarked while its
        // multilingual sibling is marked, and no display name is consulted.
        Assert.False(plain.Multilingual);
        Assert.True(multilingual.Multilingual);
        Assert.Single(catalog.Records, record => record.Multilingual);
    }

    [Fact]
    public void The_catalog_cache_round_trips_the_multilingual_mark_and_an_old_cache_reads_false()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("edge-cache-multilingual");
        Directory.CreateDirectory(dataRoot);
        var catalog = new TtsCatalogResult(
            [
                new VoiceCatalogRecord(
                    new VoiceReference("edge", "en-US-AvaMultilingualNeural"),
                    BuiltIn: true,
                    "Ava (Multilingual)",
                    Description: null,
                    VoiceGender.Female,
                    VoiceAccent.Us,
                    SourceRevision: "rev-1",
                    Available: true,
                    ProblemReason: null,
                    Multilingual: true),
            ],
            "rev-1",
            DateTimeOffset.UnixEpoch);
        CatalogCache.Save(dataRoot, catalog, new Dictionary<string, string> { ["edge"] = "rev-1" });

        CachedCatalog cached = Assert.IsType<CachedCatalog>(CatalogCache.Load(dataRoot));
        Assert.True(cached.Catalog.Records.Single().Multilingual);

        // A cache written before the record carried the mark still reads: the absent member is
        // not a malformed file and must not fail the launch.
        File.WriteAllText(
            Path.Combine(dataRoot, "catalog", "voices.json"),
            """
            {"Catalog":{"Records":[{"Reference":{"Provider":"edge","VoiceId":"en-US-AvaNeural"},"BuiltIn":true,"DisplayName":"Ava","Description":null,"Gender":2,"Accent":1,"SourceRevision":"rev-1","Available":true,"ProblemReason":null}],"SourceRevision":"rev-1","RetrievedAt":"1970-01-01T00:00:00+00:00"},"Revisions":{}}
            """);
        CachedCatalog old = Assert.IsType<CachedCatalog>(CatalogCache.Load(dataRoot));
        Assert.False(old.Catalog.Records.Single().Multilingual);
    }

    private static VoiceCatalogRecord ById(TtsCatalogResult catalog, string voiceId) =>
        catalog.Records.Single(record => record.Reference.VoiceId == voiceId);
}
