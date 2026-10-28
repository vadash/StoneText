using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The role-centric casting screen at the ViewModel seam over the real fixture workers: the
/// narrator, the two fallback reservations, and the unknown speaker lead the role rows with a
/// separation marker before the ranked characters; the picker offers US + UK accents by default
/// behind an explicit broadening toggle; a voice another role holds is crossed out, and taking it
/// moves the voice while a fallback row's reservation refuses the take; manual picks alone flip the
/// workflow's readiness status and name the deficient roles; narrowing the filter or losing the
/// catalog never erases a saved choice; a casting-preference edit never rewrites a voice
/// assignment.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastRolePickerTests
{
    // Same canned book as the cast-state round trip: Tom (male evidence), Anna (she/her), and
    // Annamary (absent evidence) at two dialogue passages each.
    private const string MergeChapter1Body =
        "Tom said, \"Where is Anna?\" Annamary answered, \"She left.\" Anna spoke, \"Here.\"";
    private const string MergeChapter2Body =
        "Tom left, \"Bye.\" \"Why?\" asked Anna. Annamary said, \"Goodbye now.\" \"Quiet,\" whispered Annamary.";

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");

    /// <summary>Canned fixture operations finish in about a second; tight IPC budgets turn any
    /// wedged worker into a fast typed failure naming the worker's own stderr instead of a hang.</summary>
    private static EdgeProviderOptions FixtureOptions(string mode) =>
        EdgeCatalogTests.Options(mode) with
        {
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
        };

    private static AnalysisResult FixtureAnalyze(
        AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress)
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
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", "booknlp_output_merge"),
            ResultFile = job.ResultFile,
            ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    private static string MergeEpub(string caseDirectory, string fileName = "cast.epub") =>
        EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", MergeChapter1Body)
            .AddChapter("Text/ch02.xhtml", MergeChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, fileName);

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry? providers = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(
            dataRoot, () => Guid.NewGuid().ToString("D"), FixtureAnalyze, providers);
        workflow.Import(MergeEpub(caseDirectory));
        workflow.Analyze();
        return workflow;
    }

    private static CastRole CharacterRole(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.CharacterId == characterId);

    private static CastRoleRowViewModel RoleRow(CastingViewModel casting, CastRoleKind kind, string? characterId = null) =>
        casting.RoleRows.Single(row => row.Kind == kind && row.Role.CharacterId == characterId);

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static void MarshalInline(Action action) => action();

    [Fact]
    public void Role_rows_lead_with_the_four_fixed_rows_then_separated_characters()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-role-rows");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());

        Assert.Equal(
            [
                (CastRoleKind.Narrator, null, 0),
                (CastRoleKind.FallbackFemale, null, 0),
                (CastRoleKind.FallbackMale, null, 0),
                (CastRoleKind.UnknownSpeaker, null, 0),
                (CastRoleKind.Character, "3", 2),
                (CastRoleKind.Character, "12", 2),
                (CastRoleKind.Character, "15", 2),
            ],
            casting.RoleRows.Select(row => (row.Kind, row.Role.CharacterId, row.PassageCount)).ToArray());
        Assert.Equal("CastingRoleRow:narrator", casting.RoleRows[0].RoleAutomationId);
        Assert.Equal("CastingRoleRow:fallback-female", casting.RoleRows[1].RoleAutomationId);
        Assert.Equal("CastingRoleRow:fallback-male", casting.RoleRows[2].RoleAutomationId);
        Assert.Equal("CastingRoleRow:unknown-speaker", casting.RoleRows[3].RoleAutomationId);
        Assert.Equal("CastingRoleRow:3", casting.RoleRows[4].RoleAutomationId);
        // Only the first character row carries the separation marker from the fixed rows.
        Assert.Equal([false, false, false, false, true, false, false],
            casting.RoleRows.Select(row => row.IsFirstCharacter).ToArray());
        // The casting preference editor exists on character roles only.
        Assert.All(casting.RoleRows.Take(4), row => Assert.False(row.IsPreferenceEditable));
        Assert.All(casting.RoleRows.Skip(4), row => Assert.True(row.IsPreferenceEditable));
        Assert.Contains("2 dialogue passages", casting.RoleRows[4].Summary, StringComparison.Ordinal);
        // An untouched role reads as not chosen, and the narrator is the active role.
        Assert.All(casting.RoleRows, row => Assert.Equal("not chosen", row.AssignmentText));
        Assert.Same(casting.RoleRows[0], casting.SelectedRoleRow);
        // Readiness is a status naming the deficient roles, never a button or a gate of its own.
        // No role holds a voice yet, so no chunk can need a fallback and the two reserved rows
        // are not among the named roles.
        Assert.False(casting.IsReady);
        Assert.StartsWith("Not ready: Narrator, Unknown speaker", casting.ReadinessText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_picker_offers_US_and_UK_voices_by_default_and_broadening_enables_unknown_accents()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-accent-filter");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());

        await casting.RefreshAsync();

        // Default filter is US + UK: the German voice, the Australian voice, and the
        // no-locale voice are not offered. Rows are flattened column then row order, so the
        // Edge female column comes first and the Edge male column after it.
        Assert.Equal(
            ["Edge female", "Edge male", "Phonon female", "Phonon male"],
            casting.PickerColumns.Select(column => column.Title).ToArray());
        Assert.Equal(
            ["en-US-AriaNeural", "en-GB-SoniaNeural", "en-GB-RyanNeural"],
            casting.Rows.Select(row => row.VoiceId).ToArray());

        casting.IsOtherAccentsEnabled = true;

        Assert.Contains(Row(casting, "en-AU-NatashaNeural"), casting.Rows);
        // The German voice is offered only inside the explicit unknown-accent broadening, in its
        // real metadata gender's column; no accent or gender is inferred from its name or its
        // "Characters" content category.
        CastingRowViewModel katja = Row(casting, "de-DE-KatjaNeural");
        Assert.Contains(katja, casting.PickerColumns[0].Rows);
        Assert.Equal(VoiceGender.Female, katja.Gender);
        Assert.Equal("unknown accent", katja.AccentLabel);
        // A voice whose catalog gender is unknown has no truthful gender column, so it follows
        // the female voices of its provider and says why.
        CastingRowViewModel noGender = Row(casting, "xx-XX-NoGenderNeural");
        Assert.Same(noGender, casting.PickerColumns[0].Rows[^1]);
        Assert.Equal("Gender unknown", noGender.ProblemText);
    }

    [Fact]
    public async Task A_metadata_unknown_gender_voice_is_selectable_and_counts_toward_readiness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-unknown-gender");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        casting.IsOtherAccentsEnabled = true;
        int problemsBefore = workflow.ReadSnapshot().Cast.Readiness.Problems.Count;

        CastingRowViewModel noGender = Row(casting, "xx-XX-NoGenderNeural");
        Assert.True(noGender.IsSelectable);
        casting.SelectedRow = noGender;

        Assert.Equal(new VoiceReference("edge", "xx-XX-NoGenderNeural"), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
        Assert.True(noGender.IsCurrentChoice);
        Assert.Same(noGender, casting.SelectedRow);
        // The pick fills the narrator's row and turns the cast into one that needs a fallback, so
        // the two reserved rows join the problems at the same time as the narrator's row clears.
        Assert.Equal(problemsBefore + 1, workflow.ReadSnapshot().Cast.Readiness.Problems.Count);
    }

    [Fact]
    public async Task A_voice_held_by_another_role_is_struck_and_taking_it_leaves_that_role_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-held");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.UnknownSpeaker);
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        // Held by an ordinary role: struck, still selectable, and still previewable.
        Assert.True(aria.IsHeldByOther);
        Assert.False(aria.IsFallbackVoiceOfOther);
        Assert.True(aria.IsSelectable);
        Assert.True(aria.PlayCommand.CanExecute(null));
        Assert.True(aria.SelectCommand.CanExecute(null));

        casting.SelectedRow = aria;

        // The pick moves the voice: the unknown speaker takes it and the earlier manual holder
        // reads unassigned rather than the pick being refused.
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[3])?.Assignment!.Voice);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
        Assert.Equal("not chosen", RoleRow(casting, CastRoleKind.Narrator).AssignmentText);
        Assert.Same(aria, casting.SelectedRow);

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.Narrator);
        CastingRowViewModel nowHeldByOther = Row(casting, "en-US-AriaNeural");
        Assert.True(nowHeldByOther.IsHeldByOther);
        Assert.True(nowHeldByOther.IsSelectable);
        Assert.True(nowHeldByOther.PlayCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_fallback_held_voice_is_struck_selectable_false_and_refused()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-fallback-held");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        CastRoleRowViewModel fallback = RoleRow(casting, CastRoleKind.FallbackFemale);
        casting.SelectedRoleRow = fallback;
        casting.SelectedRow = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.Equal(
            new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice),
            workflow.ReadSnapshot().Cast.StateOf(fallback.Role)?.Assignment!.Voice);

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.Character, "3");
        CastingRowViewModel reserved = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.True(reserved.IsHeldByOther);
        Assert.True(reserved.IsFallbackVoiceOfOther);
        Assert.False(reserved.IsSelectable);
        Assert.False(reserved.SelectCommand.CanExecute(null));

        casting.SelectedRow = reserved;

        // The reservation refuses the take: the character stays empty, the fallback row keeps
        // its voice, and the selection falls back to the character's own (absent) choice.
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.Character, "3").Role)?.Assignment);
        Assert.Equal(
            new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice),
            workflow.ReadSnapshot().Cast.StateOf(fallback.Role)?.Assignment!.Voice);
        Assert.NotSame(reserved, casting.SelectedRow);
    }

    [Fact]
    public async Task Manual_picks_alone_flip_readiness_complete_and_partial_names_exactly_missing_roles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-readiness");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        casting.IsOtherAccentsEnabled = true;

        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = casting.RoleRows[3];
        casting.SelectedRow = Row(casting, "en-GB-RyanNeural");

        // The narrator and the unknown speaker now hold voices; the two fallback rows and every
        // character still read as missing, and readiness names them.
        Assert.False(casting.IsReady);
        string partial = casting.ReadinessText;
        Assert.StartsWith("Not ready: Edge fallback female, Edge fallback male", partial, StringComparison.Ordinal);
        foreach (CastRoleRowViewModel character in casting.RoleRows.Skip(4))
            Assert.Contains(character.DisplayName, partial, StringComparison.Ordinal);
        Assert.DoesNotContain("Narrator", partial, StringComparison.Ordinal);
        Assert.DoesNotContain("Unknown speaker", partial, StringComparison.Ordinal);

        // Each fallback row takes its own gendered offline voice, and every character an explicit
        // Edge pick: the fixture catalog has exactly five usable Edge voices.
        casting.SelectedRoleRow = casting.RoleRows[1];
        casting.SelectedRow = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        casting.SelectedRoleRow = casting.RoleRows[2];
        casting.SelectedRow = Row(casting, ScriptedProviderDescriptions.MaleFallbackVoice);
        string[] remainingVoices = ["en-AU-NatashaNeural", "xx-XX-NoGenderNeural", "de-DE-KatjaNeural"];
        int index = 0;
        foreach (CastRoleRowViewModel character in casting.RoleRows.Skip(4))
        {
            casting.SelectedRoleRow = character;
            casting.SelectedRow = Row(casting, remainingVoices[index++]);
        }

        Assert.True(casting.IsReady);
        Assert.Equal("The cast is ready.", casting.ReadinessText);
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
    }

    [Fact]
    public async Task Narrowing_the_filter_keeps_an_out_of_filter_saved_choice_selected_and_counting()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-narrow-filter");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        casting.IsOtherAccentsEnabled = true;
        casting.SelectedRow = Row(casting, "en-AU-NatashaNeural");
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Role.Kind == CastRoleKind.Narrator);

        casting.IsOtherAccentsEnabled = false;

        // The out-of-filter choice stays visible, selected, available, and counted toward
        // readiness; the filter governs the offered rows only.
        CastingRowViewModel natasha = Row(casting, "en-AU-NatashaNeural");
        Assert.Same(natasha, casting.SelectedRow);
        Assert.True(natasha.IsCurrentChoice);
        Assert.True(natasha.IsAvailable);
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Role.Kind == CastRoleKind.Narrator);
        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "de-DE-KatjaNeural");
    }

    [Fact]
    public async Task A_refresh_outage_keeps_choices_visible_and_the_cast_judged_by_the_kept_catalog()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-outage");
        var scripted = new ScriptedCatalog(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new EdgeProvider(FixtureOptions("catalog-outage")));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, new TtsProviderRegistry(scripted, ScriptedProviderDescriptions.OfflineCastingProvider()));
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(scripted, ScriptedProviderDescriptions.OfflineCastingProvider()), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = casting.RoleRows[3];
        casting.SelectedRow = Row(casting, "en-GB-RyanNeural");
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Kind != CastProblemKind.Unassigned);

        await casting.RefreshAsync();

        // Both choices survive the outage, still selected, and the catalog the workflow kept is
        // the only evidence: the narrator and unknown speaker stay ready, and the rows with no
        // voice are the only thing blocking readiness.
        Assert.Same(Row(casting, "en-GB-RyanNeural"), casting.SelectedRow);
        Assert.True(Row(casting, "en-GB-RyanNeural").IsCurrentChoice);
        Assert.False(casting.IsReady);
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Kind != CastProblemKind.Unassigned);
        Assert.Equal("", RoleRow(casting, CastRoleKind.Narrator).ProblemText);
        Assert.Equal("", RoleRow(casting, CastRoleKind.UnknownSpeaker).ProblemText);
        Assert.Contains("has no fallback voice chosen yet", RoleRow(casting, CastRoleKind.FallbackFemale).ProblemText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_preference_edit_leaves_the_assignment_untouched()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-preference");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        CastRoleRowViewModel tom = RoleRow(casting, CastRoleKind.Character, "3");
        // The editor starts from the workflow's evidence suggestion.
        Assert.Equal(CastingPreference.Male, tom.Preference);

        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = tom;
        casting.SelectedRow = Row(casting, "en-GB-RyanNeural");

        tom.Preference = CastingPreference.Female;

        Assert.Equal(CastingPreference.Female, CharacterRole(workflow, "3").Preference);
        Assert.Equal(Ryan, workflow.ReadSnapshot().Cast.StateOf(CharacterRole(workflow, "3"))?.Assignment!.Voice);
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
    }

    [Fact]
    public async Task A_fresh_import_resets_the_casting_screen()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-import-reset");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => Guid.NewGuid().ToString("D"), FixtureAnalyze,
            new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.Import(MergeEpub(caseDirectory, "first.epub"));
        workflow.Analyze();
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))), MarshalInline, new NeverPlayer());
        await casting.RefreshAsync();
        casting.IsOtherAccentsEnabled = true;
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");

        workflow.Import(MergeEpub(caseDirectory, "second.epub"));
        casting.ResetForNewImport();

        Assert.Equal(4, casting.RoleRows.Count);
        Assert.All(workflow.ReadSnapshot().Cast.RoleStates, state => Assert.Null(state.Assignment));
        Assert.Empty(casting.Rows);
        Assert.False(casting.IsOtherAccentsEnabled);
        Assert.Same(casting.RoleRows[0], casting.SelectedRoleRow);
        Assert.False(casting.IsReady);
    }

    /// <summary>Returns each step's catalog in order and keeps repeating the last one, so a test
    /// scripts a success and an outage without polling call counts.</summary>
    private sealed class ScriptedCatalog(params ITtsProvider[] steps) : ITtsProvider
    {
        private int _step;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            steps[Math.Min(_step++, steps.Length - 1)].Catalog(cancellation);

        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("Role-picker tests never synthesize.");
    }

    /// <summary>The playback seam stub for tests that never preview.</summary>
    private sealed class NeverPlayer : IPreviewPlayer
    {
        public event Action<string>? OpenFailed;

        public void FailOpen(string message) => OpenFailed?.Invoke(message);

        public void Open(string path) => throw new NotSupportedException("Role-picker tests never preview.");

        public void Play()
        {
        }

        public void Close()
        {
        }
    }
}
