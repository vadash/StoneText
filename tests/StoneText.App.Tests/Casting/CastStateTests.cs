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
/// cast roles (narrator, unknown speaker, then the ranked characters), manual voice assignments
/// as provider-qualified references with manual provenance, reserved-voice rejection, the
/// readiness gate against the current non-stale catalog, retention across stale and
/// voice-disappeared catalogs, evidence-suggestion preferences that edits never rewrite, and
/// the fresh-import reset.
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

    [Fact]
    public void Cast_roles_are_narrator_unknown_speaker_then_ranked_characters()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-role-order");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, RankingEpub(caseDirectory), "booknlp_output_ranking");

        // Counts descend (4, 2, 2, 2); the equal counts break numerically (8, 23, 31), never
        // lexicographically. The narrator and unknown speaker lead, separated from characters.
        Assert.Equal(
            [
                (CastRoleKind.Narrator, null, "Narrator", 0),
                (CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0),
                (CastRoleKind.Character, "5", "Zoë", 4),
                (CastRoleKind.Character, "8", "Annamary", 2),
                (CastRoleKind.Character, "23", "Bea", 2),
                (CastRoleKind.Character, "31", "Cy", 2),
            ],
            workflow.ReadSnapshot().Cast.Roles.Select(role =>
                (role.Kind, role.CharacterId, role.DisplayName, role.PassageCount)).ToArray());
        // Casting preference is a characters-only concept.
        Assert.Null(workflow.ReadSnapshot().Cast.Roles[0].Preference);
        Assert.Null(workflow.ReadSnapshot().Cast.Roles[1].Preference);
        Assert.All(workflow.ReadSnapshot().Cast.Roles.Skip(2), role => Assert.NotNull(role.Preference));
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
    public void Empty_readiness_names_narrator_unknown_speaker_and_every_character()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-readiness-empty");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge");

        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        // Numeric tie-break (2, 2, 2) orders Tom, Anna, Annamary after the built-in roles.
        Assert.Equal(
            [
                (CastRoleKind.Narrator, CastProblemKind.Unassigned),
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
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);

        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.Equal(
            [CastRoleKind.UnknownSpeaker, CastRoleKind.Character, CastRoleKind.Character, CastRoleKind.Character],
            workflow.ReadSnapshot().Cast.Readiness.Problems.Select(problem => problem.Role.Kind).ToArray());
        Assert.All(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => Assert.Equal(CastProblemKind.Unassigned, problem.Kind));
    }

    [Fact]
    public void Fully_manual_completion_is_ready_with_no_problems_and_no_automatic_pass()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-readiness-complete");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        // Every distinct available voice in the fixture catalog except the deprecated Sonia.
        IReadOnlyList<CastRole> roles = workflow.ReadSnapshot().Cast.Roles;
        workflow.AssignVoice(roles[0], Aria);
        workflow.AssignVoice(roles[1], Ryan);
        workflow.AssignVoice(Role(workflow, "3"), new VoiceReference("edge", "xx-XX-NoGenderNeural"));
        workflow.AssignVoice(Role(workflow, "12"), new VoiceReference("edge", "en-AU-NatashaNeural"));
        workflow.AssignVoice(Role(workflow, "15"), new VoiceReference("edge", "de-DE-KatjaNeural"));

        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
    }

    [Fact]
    public void Assigning_a_reserved_voice_to_a_second_role_is_rejected_without_state_change()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-reserved");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);

        Assert.True(workflow.ReadSnapshot().Cast.IsReservedByOther(Aria, workflow.ReadSnapshot().Cast.Roles[1]));
        Assert.False(workflow.ReadSnapshot().Cast.IsReservedByOther(Aria, workflow.ReadSnapshot().Cast.Roles[0]));
        Assert.Throws<ArgumentException>(() => workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], Aria));
        // The rejection changed nothing: the holder keeps the voice, the second role stays empty.
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[1])?.Assignment);
    }

    [Fact]
    public void Readiness_reports_conflicts_independently_of_the_assignment_guard()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-conflict-defense");
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge",
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);
        // Defense probe: force the duplicate past the guard so the independent recheck shows.
        workflow.ForceAssignment(workflow.ReadSnapshot().Cast.Roles[1], Aria);

        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        // Both duplicate holders read as conflicts; the empty characters still read as unassigned.
        Assert.Equal(
            [
                (CastRoleKind.Narrator, CastProblemKind.Conflict),
                (CastRoleKind.UnknownSpeaker, CastProblemKind.Conflict),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
            ],
            workflow.ReadSnapshot().Cast.Readiness.Problems.Select(problem => (problem.Role.Kind, problem.Kind)).ToArray());
        // Reassigning one role to an unreserved voice clears both conflicts.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], Ryan);
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Kind == CastProblemKind.Conflict);
    }

    [Fact]
    public void A_refresh_outage_keeps_assignments_and_reads_as_unverified_until_recovery()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-stale");
        var scripted = new ScriptedCatalog(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new EdgeProvider(FixtureOptions("catalog-outage")),
            new EdgeProvider(FixtureOptions("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge", new TtsProviderRegistry(scripted));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], Ryan);

        workflow.RefreshCatalog(CancellationToken.None);

        // The outage keeps the last success stale-marked and erases no choice, but a stale
        // catalog never verifies availability, so the cast cannot read as ready from it.
        Assert.True(workflow.ReadSnapshot().Catalog!.IsStale);
        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.Equal(
            [
                (CastRoleKind.Narrator, CastProblemKind.AvailabilityUnverified),
                (CastRoleKind.UnknownSpeaker, CastProblemKind.AvailabilityUnverified),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
                (CastRoleKind.Character, CastProblemKind.Unassigned),
            ],
            workflow.ReadSnapshot().Cast.Readiness.Problems.Select(problem => (problem.Role.Kind, problem.Kind)).ToArray());
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);

        workflow.RefreshCatalog(CancellationToken.None);

        // A good refresh verifies again: the held assignments are valid and only the still
        // unassigned characters block readiness.
        Assert.False(workflow.ReadSnapshot().Catalog!.IsStale);
        Assert.Equal(
            [CastRoleKind.Character, CastRoleKind.Character, CastRoleKind.Character],
            workflow.ReadSnapshot().Cast.Readiness.Problems.Select(problem => problem.Role.Kind).ToArray());
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
    }

    [Fact]
    public void A_voice_missing_from_the_catalog_keeps_the_choice_with_its_problem_and_blocks_readiness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("cast-missing-voice");
        var scripted = new ScriptedCatalog(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new CatalogWithoutVoice("en-US-AriaNeural", new EdgeProvider(FixtureOptions("catalog-ok"))));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, MergeEpub(caseDirectory), "booknlp_output_merge", new TtsProviderRegistry(scripted));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);

        workflow.RefreshCatalog(CancellationToken.None);

        // The choice is never erased: it stays assigned, but the missing voice names its reason
        // and keeps the cast not ready until another voice is picked.
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        // The narrator's problem names the missing voice; the still-empty characters read as unassigned.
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
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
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
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.Import(MergeEpub(caseDirectory, "cast.epub"));
        workflow.Analyze();
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], Aria);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[1], Ryan);

        workflow.Import(MergeEpub(caseDirectory, "cast-again.epub"));

        // The fresh conversion starts from an empty cast and no catalog, like the analysis state.
        Assert.Null(workflow.ReadSnapshot().Catalog);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[1])?.Assignment);
        Assert.Equal(2, workflow.ReadSnapshot().Cast.Roles.Count);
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
