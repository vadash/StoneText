using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The cast state at the public BookWorkflow seam over the real fixture workers: the ordered
/// cast roles (narrator, the two Edge fallback rows, the unknown speaker, then the ranked
/// characters), manual voice assignments as provider-qualified references with manual
/// provenance, the fallback reservation and its gendered offline voice rule, the readiness gate
/// over the current catalog, retention when a refresh fails or a voice disappears, the manual
/// takeover that leaves the earlier holder visibly unassigned, evidence-suggestion preferences
/// that edits never rewrite, and the fresh-import reset.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastStateTests
{
    // Same canned book as the review round-trip: Tom (male evidence), Anna (she/her), and
    // Annamary (absent evidence), so every evidence suggestion is exercised unmerged.
    private const string MergeChapter1Body =
        "Tom said, \"Where is Anna?\" Annamary answered, \"She left.\" Anna spoke, \"Here.\"";
    private const string MergeChapter2Body =
        "Tom left, \"Bye.\" \"Why?\" asked Anna. Annamary said, \"Goodbye now.\" \"Quiet,\" whispered Annamary.";

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference FemaleFallback =
        new(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback =
        new(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.MaleFallbackVoice);

    /// <summary>Canned fixture operations finish in about a second; tight IPC budgets turn any
    /// wedged worker into a fast typed failure naming the worker's own stderr instead of a hang.</summary>
    private static EdgeProviderOptions FixtureOptions(string mode) =>
        EdgeCatalogTests.Options(mode) with
        {
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
        };

    private static AnalysisResult FixtureAnalyze(
        AnalysisJob job, IProgress<WorkerProtocol.AnalysisProgress>? progress,
        string fixtureDirectory, CancellationToken cancellation)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        client.Run(new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "attribution_worker.py"),
            WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", fixtureDirectory),
            ResultFile = job.ResultFile,
            ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    private static string MergeEpub(string caseDirectory, string fileName = "cast.epub")
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", MergeChapter1Body)
            .AddChapter("Text/ch02.xhtml", MergeChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string RankingEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.RankingChapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.RankingChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ranking.epub");
    }

    private static BookWorkflow AnalyzedWorkflow(
        string caseDirectory, string epubPath, string fixtureDirectory, TtsProviderRegistry? providers = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "44444444-4444-4444-4444-444444444444",
            (job, cancellation, progress) => FixtureAnalyze(job, progress, fixtureDirectory, cancellation),
            providers);
        workflow.Import(epubPath);
        workflow.Analyze();
        return workflow;
    }

    private static CastRole Role(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.CharacterId == characterId);

    private static CastRole FixedRole(BookWorkflow workflow, CastRoleKind kind) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == kind);

    /// <summary>
    /// A book whose cast is complete: the narrator and unknown speaker on Edge voices, each
    /// fallback row on its own gendered offline voice, and every character on the voice the test
    /// names. Used by the tests that care about a state other than assignment.
    /// </summary>
    private static void AssignCompleteCast(BookWorkflow workflow, params (string CharacterId, VoiceReference Voice)[] characters)
    {
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), Aria);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), Ryan);
        foreach ((string characterId, VoiceReference voice) in characters)
            workflow.AssignVoice(Role(workflow, characterId), voice);
    }

    [Fact]
    public void Cast_roles_lead_with_the_four_fixed_rows_then_ranked_characters()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-role-order");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, RankingEpub(caseDirectory), "booknlp_output_ranking");

        // The four fixed rows lead in a fixed order, then the characters descend by passage
        // count (4, 2, 2, 2); the equal counts break numerically (8, 23, 31), never
        // lexicographically.
        Assert.Equal(
            [
                (CastRoleKind.Narrator, null, "Narrator", 0),
                (CastRoleKind.FallbackFemale, null, "Edge fallback female", 0),
                (CastRoleKind.FallbackMale, null, "Edge fallback male", 0),
                (CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0),
                (CastRoleKind.Character, "5", "Zoë", 4),
                (CastRoleKind.Character, "8", "Annamary", 2),
                (CastRoleKind.Character, "23", "Bea", 2),
                (CastRoleKind.Character, "31", "Cy", 2),
            ],
            workflow.ReadSnapshot().Cast.Roles.Select(role =>
                (role.Kind, role.CharacterId, role.DisplayName, role.PassageCount)).ToArray());
        // Casting preference is a characters-only concept.
        Assert.All(workflow.ReadSnapshot().Cast.Roles.Take(4), role => Assert.Null(role.Preference));
        Assert.All(workflow.ReadSnapshot().Cast.Roles.Skip(4), role => Assert.NotNull(role.Preference));
    }

    [Fact]
    public void Manual_assignment_stores_the_provider_qualified_voice_with_manual_provenance()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-assignment");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);

        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);

        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
    }

    [Fact]
    public void Empty_readiness_names_every_fixed_row_and_every_character()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-readiness-empty");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge");

        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        // Numeric tie-break (2, 2, 2) orders Tom, Anna, Annamary after the four fixed rows.
        Assert.Equal(
            [
                (CastRoleKind.Narrator, CastProblemKind.Unassigned),
                (CastRoleKind.FallbackFemale, CastProblemKind.Unassigned),
                (CastRoleKind.FallbackMale, CastProblemKind.Unassigned),
                (CastRoleKind.UnknownSpeaker, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
            ],
            workflow.ReadSnapshot().Cast.Readiness.Problems.Select(problem => (problem.Role.Kind, problem.Kind)).ToArray());
    }

    [Fact]
    public void Partial_readiness_names_exactly_the_remaining_roles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-readiness-partial");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), Aria);

        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.Equal(
            [
                CastRoleKind.FallbackFemale,
                CastRoleKind.FallbackMale,
                CastRoleKind.UnknownSpeaker,
                CastRoleKind.Character,
                CastRoleKind.Character,
                CastRoleKind.Character,
            ],
            workflow.ReadSnapshot().Cast.Readiness.Problems.Select(problem => problem.Role.Kind).ToArray());
        Assert.All(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => Assert.Equal(CastProblemKind.Unassigned, problem.Kind));
    }

    [Fact]
    public void Fully_manual_completion_is_ready_with_no_problems_and_no_automatic_pass()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-readiness-complete");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // Every role holds a distinct available voice: the two fallback rows hold the offline
        // voices reserved for them, and every character a distinct Edge voice.
        AssignCompleteCast(
            workflow,
            ("3", new VoiceReference("edge", "xx-XX-NoGenderNeural")),
            ("12", new VoiceReference("edge", "en-AU-NatashaNeural")),
            ("15", new VoiceReference("edge", "de-DE-KatjaNeural")));

        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
    }

    [Fact]
    public void A_fallback_row_refuses_an_edge_voice_and_a_phonon_voice_of_the_wrong_gender()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-fallback-voice-rule");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        CastRole female = FixedRole(workflow, CastRoleKind.FallbackFemale);

        // A voice from the online provider is not the fallback's to hold, however usable it is.
        ArgumentException online = Assert.Throws<ArgumentException>(() => workflow.AssignVoice(female, Aria));
        Assert.Contains("only holds a Phonon female voice", online.Message, StringComparison.Ordinal);
        // The offline provider's male voice is the wrong gender for this row.
        ArgumentException wrongGender = Assert.Throws<ArgumentException>(() => workflow.AssignVoice(female, MaleFallback));
        Assert.Contains("only holds a Phonon female voice", wrongGender.Message, StringComparison.Ordinal);
        // Its own gender's offline voice is exactly what the row exists for.
        workflow.AssignVoice(female, FemaleFallback);
        Assert.Equal(
            new CastAssignment(FemaleFallback, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(female)?.Assignment);
    }

    [Fact]
    public void A_character_cannot_take_a_fallback_voice_and_readiness_names_the_reservation()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-fallback-reserved");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);

        ArgumentException refusal = Assert.Throws<ArgumentException>(
            () => workflow.AssignVoice(Role(workflow, "3"), FemaleFallback));

        Assert.Contains("is reserved as the Edge fallback female fallback", refusal.Message, StringComparison.Ordinal);
        // The refusal changed nothing: the fallback row keeps its voice, the character stays empty.
        Assert.Equal(
            new CastAssignment(FemaleFallback, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(FixedRole(workflow, CastRoleKind.FallbackFemale))?.Assignment);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
    }

    [Fact]
    public void A_manual_assignment_takes_a_voice_from_an_earlier_holder_and_leaves_it_visibly_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-takeover");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        CastRole narrator = FixedRole(workflow, CastRoleKind.Narrator);
        CastRole tom = Role(workflow, "3");
        workflow.AssignVoice(narrator, Aria);
        Assert.True(workflow.ReadSnapshot().Cast.HeldByOther(Aria, tom));
        Assert.Null(workflow.ReadSnapshot().Cast.FallbackOwnerOf(Aria, tom));

        workflow.AssignVoice(tom, Aria);

        // The user picked the voice for this row: the earlier holder loses it outright, is not
        // relocated, and reads as having no voice rather than as a hidden conflict.
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(tom)?.Assignment);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(narrator)?.Assignment);
        Assert.Equal(
            "Narrator has no voice chosen yet.",
            workflow.ReadSnapshot().Cast.StateOf(narrator)?.Problem);
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Kind == CastProblemKind.Conflict);
        CastRoleProblem unassigned = workflow.ReadSnapshot().Cast.Readiness.Problems
            .Single(problem => problem.Role.Kind == CastRoleKind.Narrator);
        Assert.Equal(CastProblemKind.Unassigned, unassigned.Kind);
    }

    [Fact]
    public void Readiness_reports_conflicts_independently_of_the_assignment_guard()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-conflict-defense");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), Aria);
        // Defense probe: force the duplicate past the guard so the independent recheck shows.
        workflow.ForceAssignment(FixedRole(workflow, CastRoleKind.UnknownSpeaker), Aria);

        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        // Both duplicate holders read as conflicts; every empty row still reads as unassigned.
        Assert.Equal(
            [
                (CastRoleKind.Narrator, CastProblemKind.Conflict),
                (CastRoleKind.FallbackFemale, CastProblemKind.Unassigned),
                (CastRoleKind.FallbackMale, CastProblemKind.Unassigned),
                (CastRoleKind.UnknownSpeaker, CastProblemKind.Conflict),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
            ],
            workflow.ReadSnapshot().Cast.Readiness.Problems.Select(problem => (problem.Role.Kind, problem.Kind)).ToArray());
        // Reassigning one role to an unreserved voice clears both conflicts.
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), Ryan);
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Kind == CastProblemKind.Conflict);
    }

    [Fact]
    public void A_failed_refresh_keeps_the_previous_catalog_and_the_cast_judged_by_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-outage");
        var scripted = new ScriptedCatalog(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new EdgeProvider(FixtureOptions("catalog-outage")),
            new EdgeProvider(FixtureOptions("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            new TtsProviderRegistry(scripted, ScriptedProviderDescriptions.OfflineCastingProvider()));
        workflow.RefreshCatalog(CancellationToken.None);
        AssignCompleteCast(
            workflow,
            ("3", new VoiceReference("edge", "xx-XX-NoGenderNeural")),
            ("12", new VoiceReference("edge", "en-AU-NatashaNeural")),
            ("15", new VoiceReference("edge", "de-DE-KatjaNeural")));
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
        TtsCatalogResult kept = workflow.ReadSnapshot().Catalog!;

        CatalogRead outage = workflow.RefreshCatalog(CancellationToken.None);

        // The failure is reported beside the catalog the workflow still holds, unchanged: the
        // cast is judged by what that catalog says about each voice, never by its age.
        Assert.NotNull(outage.FailureMessage);
        Assert.Same(kept, outage.Catalog);
        Assert.Same(kept, workflow.ReadSnapshot().Catalog);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
        Assert.Equal(new CastAssignment(new VoiceReference("edge", "xx-XX-NoGenderNeural"), VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);

        CatalogRead recovered = workflow.RefreshCatalog(CancellationToken.None);

        Assert.Null(recovered.FailureMessage);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
    }

    [Fact]
    public void A_voice_missing_from_the_catalog_keeps_the_choice_with_its_problem_and_blocks_readiness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-missing-voice");
        var scripted = new ScriptedCatalog(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new CatalogWithoutVoice("en-US-AriaNeural", new EdgeProvider(FixtureOptions("catalog-ok"))));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            new TtsProviderRegistry(scripted, ScriptedProviderDescriptions.OfflineCastingProvider()));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), Aria);

        workflow.RefreshCatalog(CancellationToken.None);

        // The choice is never erased: it stays assigned, but the missing voice names its reason
        // and keeps the cast not ready until another voice is picked.
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(FixedRole(workflow, CastRoleKind.Narrator))?.Assignment);
        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        // The narrator's problem names the missing voice; the still-empty rows read as unassigned.
        CastRoleProblem narrator = workflow.ReadSnapshot().Cast.Readiness.Problems.Single(problem => problem.Role.Kind == CastRoleKind.Narrator);
        Assert.Equal(CastProblemKind.VoiceUnavailable, narrator.Kind);
        Assert.Contains("no longer in the service catalog", narrator.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Casting_preference_is_the_evidence_suggestion_until_edited_and_edits_never_touch_assignments()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-preference");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);

        // Initial suggestions come straight from the referential evidence: he/him/his, she/her,
        // and absent evidence.
        Assert.Equal(CastingPreference.Male, Role(workflow, "3").Preference);
        Assert.Equal(CastingPreference.Female, Role(workflow, "12").Preference);
        Assert.Equal(CastingPreference.Unrestricted, Role(workflow, "15").Preference);

        CastRole tom = Role(workflow, "3");
        workflow.AssignVoice(tom, Aria);
        workflow.SetCastingPreference("3", CastingPreference.Female);

        // The edit moves the preference only; the held assignment is never rewritten.
        Assert.Equal(CastingPreference.Female, Role(workflow, "3").Preference);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(Role(workflow, "3"))?.Assignment);
    }

    [Fact]
    public void A_new_import_resets_the_cast_state()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-import-reset");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => Guid.NewGuid().ToString("D"),
            (job, cancellation, progress) => FixtureAnalyze(job, progress, "booknlp_output_merge", cancellation),
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.Import(MergeEpub(caseDirectory, "cast.epub"));
        workflow.Analyze();
        workflow.RefreshCatalog(CancellationToken.None);
        AssignCompleteCast(
            workflow,
            ("3", new VoiceReference("edge", "xx-XX-NoGenderNeural")),
            ("12", new VoiceReference("edge", "en-AU-NatashaNeural")),
            ("15", new VoiceReference("edge", "de-DE-KatjaNeural")));
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);

        workflow.Import(MergeEpub(caseDirectory, "cast-again.epub"));

        // The fresh conversion starts from an empty cast and no catalog, like the analysis state:
        // the four fixed rows remain and nothing holds a voice.
        Assert.Null(workflow.ReadSnapshot().Catalog);
        Assert.Equal(4, workflow.ReadSnapshot().Cast.Roles.Count);
        Assert.All(workflow.ReadSnapshot().Cast.RoleStates, state => Assert.Null(state.Assignment));
        Assert.All(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => Assert.Equal(CastProblemKind.Unassigned, problem.Kind));
    }

    /// <summary>Returns each step's catalog in order and keeps repeating the last one, so a test
    /// scripts success, outage, and recovery without polling call counts.</summary>
    private sealed class ScriptedCatalog(params ITtsProvider[] steps) : ITtsProvider
    {
        private int _step;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            steps[Math.Min(_step++, steps.Length - 1)].Catalog(cancellation);

        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("Cast-state tests never synthesize.");
    }

    /// <summary>Serves the wrapped catalog with one voice dropped, the catalog-changed shape of a
    /// voice disappearing from the service list.</summary>
    private sealed class CatalogWithoutVoice(string voiceId, ITtsProvider inner) : ITtsProvider
    {
        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation)
        {
            TtsCatalogResult catalog = inner.Catalog(cancellation);
            return new TtsCatalogResult(
                catalog.Records.Where(record => record.Reference.VoiceId != voiceId).ToArray(),
                catalog.SourceRevision,
                catalog.RetrievedAt);
        }

        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("Cast-state tests never synthesize.");
    }
}
