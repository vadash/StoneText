using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The catalog refresh at the public BookWorkflow seam over scripted providers: a provider that
/// declares itself unavailable is never asked for its catalog and contributes no records, one
/// provider's failed read keeps only that provider's previous rows while the others' fresh rows
/// land, and a read in which no provider succeeds leaves the held catalog instance untouched.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class CatalogRefreshTests
{
    private static BookWorkflow AnalyzedWorkflow(
        string caseDirectory, string epubPath, string fixtureDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            epubPath,
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze(fixtureDirectory, job, cancellation, progress),
            dataRoot,
            () => "55555555-5555-5555-5555-555555555555",
            providers);
        return workflow;
    }

    private static BookWorkflow Workflow(
        string caseName, TtsProviderRegistry providers)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(caseName);
        return AnalyzedWorkflow(
            caseDirectory, AnalysisFixtures.MergeEpub(caseDirectory, "catalog.epub"), "booknlp_output_merge",
            providers);
    }

    private static VoiceCatalogRecord Record(string providerId, string voiceId, string revision) => new(
        new VoiceReference(providerId, voiceId),
        BuiltIn: true,
        voiceId,
        Description: null,
        VoiceGender.Female,
        VoiceAccent.Us,
        revision,
        Available: true,
        ProblemReason: null);

    private static TtsCatalogResult Catalog(string providerId, string voiceId, string revision) => new(
        [Record(providerId, voiceId, revision)],
        revision,
        DateTimeOffset.UnixEpoch);

    private static Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> NeverSynthesizes =>
        (TtsSynthesisRequest _, TtsSynthesisSettings _, CancellationToken _) =>
            throw new NotSupportedException("A catalog refresh test never synthesizes.");

    [Fact]
    public void An_unavailable_provider_is_never_asked_and_the_other_provider_still_refreshes()
    {
        const string reason = "the Edge worker interpreter is missing: worker/edge";
        var edge = new ScriptedProvider(
            Catalog("edge", "unused-voice", "edge-rev-1"),
            NeverSynthesizes,
            ScriptedProviderDescriptions.Edge with { Available = false, AvailabilityReason = reason });
        BookWorkflow workflow = Workflow(
            "catalog-refresh-unavailable",
            new TtsProviderRegistry(edge, ScriptedProviderDescriptions.OfflineCastingProvider()));

        CatalogRead read = workflow.RefreshCatalog(CancellationToken.None);

        Assert.Equal(0, edge.CatalogCalls);
        Assert.All(read.Catalog!.Records, record => Assert.Equal(ScriptedProviderDescriptions.WavProviderId, record.Reference.Provider));
        string problem = Assert.Single(read.ProviderProblems);
        Assert.Contains("edge", problem, StringComparison.Ordinal);
        Assert.Contains(reason, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failing_provider_keeps_its_previous_rows_while_the_other_provider_refreshes()
    {
        var edge = new SwitchingProvider(
            ScriptedProviderDescriptions.Edge,
            new ScriptedProvider(Catalog("edge", "edge-voice", "edge-rev-1"), NeverSynthesizes),
            new FailingCatalogProvider());
        var phonon = new SwitchingProvider(
            ScriptedProviderDescriptions.Wav,
            new ScriptedProvider(Catalog(ScriptedProviderDescriptions.WavProviderId, "phonon-first", "phonon-rev-1"), NeverSynthesizes),
            new ScriptedProvider(Catalog(ScriptedProviderDescriptions.WavProviderId, "phonon-new", "phonon-rev-2"), NeverSynthesizes));
        BookWorkflow workflow = Workflow(
            "catalog-refresh-failure",
            new TtsProviderRegistry(edge, phonon));
        workflow.RefreshCatalog(CancellationToken.None);

        CatalogRead read = workflow.RefreshCatalog(CancellationToken.None);

        Assert.Equal(
            ["edge-voice", "phonon-new"],
            read.Catalog!.Records.Select(record => record.Reference.VoiceId).ToArray());
        Assert.Equal("edge-rev-1+phonon-rev-2", read.Catalog.SourceRevision);
        string problem = Assert.Single(read.ProviderProblems);
        Assert.Contains("edge", problem, StringComparison.Ordinal);
        Assert.Contains("The voice catalog is unavailable.", problem, StringComparison.Ordinal);
        Assert.Same(read.Catalog, workflow.ReadSnapshot().Cast.Catalog);
    }

    [Fact]
    public void No_provider_succeeding_leaves_the_previous_catalog_and_revisions_untouched()
    {
        var edge = new SwitchingProvider(
            ScriptedProviderDescriptions.Edge,
            new ScriptedProvider(Catalog("edge", "edge-voice", "edge-rev-1"), NeverSynthesizes),
            new FailingCatalogProvider());
        BookWorkflow workflow = Workflow("catalog-refresh-all-failed", new TtsProviderRegistry(edge));
        TtsCatalogResult kept = workflow.RefreshCatalog(CancellationToken.None).Catalog!;

        CatalogRead read = workflow.RefreshCatalog(CancellationToken.None);

        Assert.Same(kept, read.Catalog);
        Assert.Same(kept, workflow.ReadSnapshot().Catalog);
        Assert.NotEmpty(read.ProviderProblems);
    }

    /// <summary>Returns each step's provider in order and keeps repeating the last one, so a test
    /// scripts a success and a failure without polling call counts. It reports the description
    /// the test binds, because the registry captures one description per held provider.</summary>
    private sealed class SwitchingProvider(TtsProviderDescription description, params ITtsProvider[] steps) : ITtsProvider
    {
        private int _step;

        public TtsProviderDescription Describe() => description;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            steps[Math.Min(_step++, steps.Length - 1)].Catalog(cancellation);

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("A catalog refresh test never synthesizes.");
    }
}
