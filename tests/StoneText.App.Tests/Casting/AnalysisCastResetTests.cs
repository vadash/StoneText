using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// The cast reset a fresh import and a successful analysis apply at the public BookWorkflow seam:
/// an import pre-fills the four ever-present static roles from the remembered settings voices, the
/// cast lands at round 0 with a manual assignment made before the analysis intact, and readiness
/// still judges the manual voice against the catalog. A failed analysis leaves the cast exactly as
/// it was.
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class AnalysisCastResetTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private static string BookEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.Chapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.Chapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "book.epub");
    }

    private static CastRole NarratorOf(BookWorkflow workflow) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);

    [Fact]
    public void A_successful_analysis_keeps_the_manual_narrator_and_lands_at_round_zero()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-cast-reset");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);
        CastRole narrator = NarratorOf(workflow);
        workflow.AssignVoice(narrator, Aria, CastingChoices.None);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(0, cast.Round);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), cast.StateOf(narrator)?.Assignment);
        Assert.DoesNotContain(cast.Readiness.Problems, problem => problem.Role.Kind == CastRoleKind.Narrator);
        Assert.Contains(cast.Roles, role => role.Kind == CastRoleKind.Character && role.DisplayName == "Tom");
    }

    [Fact]
    public void A_successful_analysis_applies_a_remembered_static_voice_as_manual()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-remembered-voice");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "77777777-7777-7777-7777-777777777777",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            rememberedVoices: () => [new RememberedVoice("narrator", Aria.Provider, Aria.VoiceId)]);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            cast.StateOf(NarratorOf(workflow))?.Assignment);
    }

    [Fact]
    public void A_fresh_import_prefills_the_remembered_static_voices_before_any_analysis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-remembered-prefill");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var fallbackFemale = new VoiceReference(
            ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.FemaleFallbackVoice);
        var fallbackMale = new VoiceReference(
            ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.MaleFallbackVoice);
        var unknown = new VoiceReference("edge", "en-GB-RyanNeural");
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "dddddddd-dddd-dddd-dddd-dddddddddddd",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            rememberedVoices: () =>
            [
                new RememberedVoice("narrator", Aria.Provider, Aria.VoiceId),
                new RememberedVoice("fallback-female", fallbackFemale.Provider, fallbackFemale.VoiceId),
                new RememberedVoice("fallback-male", fallbackMale.Provider, fallbackMale.VoiceId),
                new RememberedVoice("unknown-speaker", unknown.Provider, unknown.VoiceId),
            ]);
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.Import(BookEpub(caseDirectory));

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            cast.StateOf(cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator))?.Assignment);
        Assert.Equal(
            new CastAssignment(fallbackFemale, VoiceProvenance.Manual),
            cast.StateOf(cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackFemale))?.Assignment);
        Assert.Equal(
            new CastAssignment(fallbackMale, VoiceProvenance.Manual),
            cast.StateOf(cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackMale))?.Assignment);
        Assert.Equal(
            new CastAssignment(unknown, VoiceProvenance.Manual),
            cast.StateOf(cast.Roles.Single(role => role.Kind == CastRoleKind.UnknownSpeaker))?.Assignment);
    }

    [Fact]
    public void A_remembered_voice_absent_from_the_catalog_leaves_the_static_role_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-remembered-absent");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "88888888-8888-8888-8888-888888888888",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            rememberedVoices: () => [new RememberedVoice("narrator", "edge", "en-US-NotInTheCatalogNeural")]);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Null(cast.StateOf(NarratorOf(workflow))?.Assignment);
    }

    [Fact]
    public void A_remembered_static_voice_takes_the_voice_from_a_kept_manual_assignment()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-remembered-takeover");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "99999999-9999-9999-9999-999999999999",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            rememberedVoices: () => [new RememberedVoice("narrator", Aria.Provider, Aria.VoiceId)]);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);
        CastRole unknown = workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.UnknownSpeaker);
        workflow.AssignVoice(unknown, Aria, CastingChoices.None);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            cast.StateOf(NarratorOf(workflow))?.Assignment);
        Assert.Null(cast.StateOf(unknown)?.Assignment);
    }

    [Fact]
    public void A_remembered_static_voice_takes_the_voice_from_a_kept_character_manual_assignment()
    {
        CastRole narrator = new(CastRoleKind.Narrator, null, "Narrator", 0, null);
        CastRole character = new(CastRoleKind.Character, "3", "Tom", 2, null);
        var kept = new Dictionary<string, CastAssignment>(StringComparer.Ordinal)
        {
            ["3"] = new CastAssignment(Aria, VoiceProvenance.Manual),
        };
        var catalog = new TtsCatalogResult(
            [new VoiceCatalogRecord(Aria, true, "Aria", null, VoiceGender.Female, VoiceAccent.Us, "rev", true, null)],
            "rev",
            DateTimeOffset.UnixEpoch);

        IReadOnlyDictionary<string, CastAssignment> applied = CastReset.ApplyRemembered(
            kept,
            [narrator, character],
            [new RememberedVoice("narrator", Aria.Provider, Aria.VoiceId)],
            catalog,
            TtsProviderRegistry.Empty);

        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), applied["narrator"]);
        Assert.DoesNotContain("3", applied.Keys);
    }

    [Fact]
    public void A_remembered_fallback_voice_from_a_provider_that_cannot_serve_leaves_the_row_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-remembered-edge-fallback");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            rememberedVoices: () => [new RememberedVoice("fallback-female", Aria.Provider, Aria.VoiceId)]);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        CastRole fallback =
            cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackFemale);
        Assert.Null(cast.StateOf(fallback)?.Assignment);
    }

    [Fact]
    public void A_remembered_wrong_gender_fallback_voice_leaves_the_row_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-remembered-wrong-gender-fallback");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            rememberedVoices: () =>
                [new RememberedVoice("fallback-female", ScriptedProviderDescriptions.WavProviderId,
                    ScriptedProviderDescriptions.MaleFallbackVoice)]);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        CastRole fallback =
            cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackFemale);
        Assert.Null(cast.StateOf(fallback)?.Assignment);
    }

    [Fact]
    public void A_remembered_gender_matched_fallback_voice_is_applied_as_manual()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-remembered-matched-fallback");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var voice = new VoiceReference(
            ScriptedProviderDescriptions.WavProviderId,
            ScriptedProviderDescriptions.FemaleFallbackVoice);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "cccccccc-cccc-cccc-cccc-cccccccccccc",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress),
            providers,
            rememberedVoices: () => [new RememberedVoice("fallback-female", voice.Provider, voice.VoiceId)]);
        workflow.Import(BookEpub(caseDirectory));
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.Analyze();

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        CastRole fallback =
            cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackFemale);
        Assert.Equal(new CastAssignment(voice, VoiceProvenance.Manual), cast.StateOf(fallback)?.Assignment);
    }

    [Fact]
    public void A_failed_analysis_leaves_the_manual_assignment_and_the_round_as_they_were()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-cast-reset-failure");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "66666666-6666-6666-6666-666666666666",
            (job, cancellation, progress, _) => throw new AnalysisFailedException(
                "Scripted worker failure.", AnalysisFailureKind.WorkerReported));
        workflow.Import(BookEpub(caseDirectory));
        CastRole narrator = NarratorOf(workflow);
        workflow.AssignVoice(narrator, Aria, CastingChoices.None);
        int roundBefore = workflow.ReadSnapshot().Cast.Round;
        CastAssignment? assignmentBefore = workflow.ReadSnapshot().Cast.StateOf(narrator)?.Assignment;

        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Null(workflow.ReadSnapshot().Analysis);
        Assert.Equal(roundBefore, cast.Round);
        Assert.Equal(assignmentBefore, cast.StateOf(narrator)?.Assignment);
    }
}
