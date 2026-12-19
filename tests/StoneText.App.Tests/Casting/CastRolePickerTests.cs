using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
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
/// behind an explicit broadening toggle; a voice another role holds keeps its row, previews, and
/// reports its holder, and taking it moves the voice while a fallback row's reservation refuses
/// the take; manual picks alone flip the workflow's readiness status and name the deficient
/// roles; narrowing the filter or losing the catalog never erases a saved choice; a
/// casting-preference edit never rewrites a voice assignment.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed partial class CastRolePickerTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry? providers = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "cast.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers);
        return workflow;
    }

    private static CastRole CharacterRole(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.CharacterId == characterId);

    private static CastRoleRowViewModel RoleRow(CastingViewModel casting, CastRoleKind kind, string? characterId = null) =>
        casting.RoleRows.Single(row => row.Kind == kind && row.Role.CharacterId == characterId);

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static void MarshalInline(Action action) => action();

    /// <summary>The provider columns the registry's captured descriptions imply: one per provider,
    /// in registry order, each with a female and a male section.</summary>
    private static string[] DerivedColumns(TtsProviderRegistry providers) =>
        [.. providers.Descriptions.Select(description => description.ProviderId)];

    [Fact]
    public void Role_rows_lead_with_the_four_fixed_rows_then_separated_characters()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-role-rows");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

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
        // An untouched role reads as not chosen, and the narrator is the active role.
        Assert.All(casting.RoleRows, row => Assert.Equal("not chosen", row.AssignmentText));
        Assert.Same(casting.RoleRows[0], casting.SelectedRoleRow);
        // Readiness is a status naming the deficient roles, never a button or a gate of its own.
        // No role holds a voice yet, so every row is named, both fallback rows included.
        Assert.False(casting.IsReady);
        Assert.StartsWith(
            "Not ready: Narrator, Fallback female, Fallback male, Unknown speaker",
            casting.ReadinessText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_picker_offers_US_and_UK_voices_by_default_and_broadening_enables_unknown_accents()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-accent-filter");
        var providers = new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        var casting = TestViewModels.Casting(workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // The registry holds one available provider, so it contributes one column with its two
        // sections, female then male. Default filter is US + UK: the German voice, the Australian
        // voice, and the no-locale voice are not offered. Rows are flattened section then row
        // order, so the Edge female section comes first and the Edge male section after it.
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => column.Provider).ToArray());
        Assert.Equal(
            ["female", "male"],
            casting.PickerColumns[0].Sections.Select(section => section.GenderWord).ToArray());
        Assert.Equal(
            ["en-US-AriaNeural", "en-GB-SoniaNeural", "en-GB-RyanNeural"],
            casting.Rows.Select(row => row.VoiceId).ToArray());

        casting.IsOtherAccentsEnabled = true;

        Assert.Contains(Row(casting, "en-AU-NatashaNeural"), casting.Rows);
        // The German voice is offered only inside the explicit unknown-accent broadening, in its
        // real metadata gender's section; no accent or gender is inferred from its name or its
        // "Characters" content category.
        CastingRowViewModel katja = Row(casting, "de-DE-KatjaNeural");
        Assert.Contains(katja, casting.PickerColumns[0].Female.Rows);
        Assert.Equal(VoiceGender.Female, katja.Gender);
        Assert.Equal("unknown accent", katja.AccentLabel);
        // A voice whose catalog gender is unknown has no truthful gender section, so it follows
        // the female voices of its provider and says why.
        CastingRowViewModel noGender = Row(casting, "xx-XX-NoGenderNeural");
        Assert.Same(noGender, casting.PickerColumns[0].Female.Rows[^1]);
        Assert.Equal("Gender unknown", noGender.ProblemText);
    }

    [Fact]
    public async Task A_metadata_unknown_gender_voice_is_selectable_and_counts_toward_readiness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-unknown-gender");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.IsOtherAccentsEnabled = true;
        int problemsBefore = workflow.ReadSnapshot().Cast.Readiness.Problems.Count;

        CastingRowViewModel noGender = Row(casting, "xx-XX-NoGenderNeural");
        Assert.True(noGender.IsSelectable);
        casting.SelectedRow = noGender;

        Assert.Equal(new VoiceReference("edge", "xx-XX-NoGenderNeural"), workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
        Assert.True(noGender.IsCurrentChoice);
        Assert.Same(noGender, casting.SelectedRow);
        // The pick fills the narrator's row. Both fallback rows were already required, so the
        // problem list shrinks by exactly the narrator's own entry.
        Assert.Equal(problemsBefore - 1, workflow.ReadSnapshot().Cast.Readiness.Problems.Count);
        Assert.DoesNotContain(
            workflow.ReadSnapshot().Cast.Readiness.Problems,
            problem => problem.Role.Kind == CastRoleKind.Narrator);
    }

    [Fact]
    public async Task A_voice_held_by_another_role_is_in_use_and_taking_it_leaves_that_role_unassigned()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-held");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.UnknownSpeaker);
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        // Held by an ordinary role: marked in use in text, still selectable, and still previewable.
        Assert.Equal(VoiceMarkKind.Held, aria.MarkKind);
        Assert.Equal("in use · Narrator", aria.MarkText);
        Assert.False(aria.IsStruck);
        Assert.Null(aria.RefusalReason);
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
        Assert.Equal(VoiceMarkKind.Held, nowHeldByOther.MarkKind);
        Assert.Equal("in use · Unknown speaker", nowHeldByOther.MarkText);
        Assert.True(nowHeldByOther.IsSelectable);
        Assert.True(nowHeldByOther.PlayCommand.CanExecute(null));
    }

    [Fact]
    public async Task Manual_picks_alone_flip_readiness_complete_and_partial_names_exactly_missing_roles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-readiness");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.IsOtherAccentsEnabled = true;

        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = casting.RoleRows[3];
        casting.SelectedRow = Row(casting, "en-GB-RyanNeural");

        // The narrator and the unknown speaker now hold voices; the two fallback rows and every
        // character still read as missing, and readiness names them.
        Assert.False(casting.IsReady);
        string partial = casting.ReadinessText;
        Assert.StartsWith("Not ready: Fallback female, Fallback male", partial, StringComparison.Ordinal);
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
    public async Task Narrowing_the_accent_filter_hides_an_out_of_filter_choice_and_the_title_names_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-narrow-filter");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.IsOtherAccentsEnabled = true;
        casting.SelectedRow = Row(casting, "en-AU-NatashaNeural");
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Role.Kind == CastRoleKind.Narrator);

        casting.IsOtherAccentsEnabled = false;

        // The filter governs the offer alone: the row is gone, the cast keeps its assignment and
        // its readiness, and the title names the voice the picker no longer shows.
        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "en-AU-NatashaNeural");
        Assert.Null(casting.SelectedRow);
        Assert.Equal(
            new VoiceReference("edge", "en-AU-NatashaNeural"),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Role.Kind == CastRoleKind.Narrator);
        Assert.Contains("· holds Natasha", casting.PickerTitle, StringComparison.Ordinal);
        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "de-DE-KatjaNeural");
    }

    [Fact]
    public async Task A_refresh_outage_keeps_choices_visible_and_the_cast_judged_by_the_kept_catalog()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-outage");
        var scripted = new ScriptedCatalog(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-outage")));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, new TtsProviderRegistry(scripted, ScriptedProviderDescriptions.OfflineCastingProvider()));
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(scripted, ScriptedProviderDescriptions.OfflineCastingProvider()), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = casting.RoleRows[3];
        casting.SelectedRow = Row(casting, "en-GB-RyanNeural");
        Assert.DoesNotContain(workflow.ReadSnapshot().Cast.Readiness.Problems, problem => problem.Kind != CastProblemKind.Unassigned);

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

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
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastRoleRowViewModel tom = RoleRow(casting, CastRoleKind.Character, "3");
        // The editor starts from the workflow's evidence suggestion and names its source.
        Assert.Equal(CastingPreference.Male, tom.Preference);
        Assert.Equal(PreferenceSource.Pronouns, tom.PreferenceSource);
        Assert.Equal("from pronouns", tom.SourceText);
        Assert.False(tom.ResetPreferenceCommand.CanExecute(null));

        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = tom;
        casting.SelectedRow = Row(casting, "en-GB-RyanNeural");

        tom.Preference = CastingPreference.Female;

        // The pick is the user's, reaches the workflow, and moves no voice.
        Assert.Equal(CastingPreference.Female, CharacterRole(workflow, "3").Preference);
        Assert.Equal(PreferenceSource.User, tom.PreferenceSource);
        Assert.Equal("yours", tom.SourceText);
        Assert.True(tom.ResetPreferenceCommand.CanExecute(null));
        Assert.Equal(Ryan, workflow.ReadSnapshot().Cast.StateOf(CharacterRole(workflow, "3"))?.Assignment!.Voice);
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);

        // A catalog refresh never resets a user pick.
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        Assert.Equal(PreferenceSource.User, tom.PreferenceSource);
        Assert.Equal("yours", tom.SourceText);
        Assert.Equal(CastingPreference.Female, CharacterRole(workflow, "3").Preference);

        tom.ResetPreferenceCommand.Execute(null);

        // Reset returns the row to the evidence and leaves both assignments exactly as they were.
        Assert.Equal(CastingPreference.Male, tom.Preference);
        Assert.Equal(PreferenceSource.Pronouns, tom.PreferenceSource);
        Assert.Equal("from pronouns", tom.SourceText);
        Assert.Equal(CastingPreference.Male, CharacterRole(workflow, "3").Preference);
        Assert.Equal(Ryan, workflow.ReadSnapshot().Cast.StateOf(CharacterRole(workflow, "3"))?.Assignment!.Voice);
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
    }

    [Fact]
    public void A_gender_tag_source_labels_the_preference_from_the_gender_tag()
    {
        var role = new CastRole(
            CastRoleKind.Character,
            "3",
            "Tom",
            2,
            CastingPreference.Female,
            PreferenceSource.GenderTag);
        var row = new CastRoleRowViewModel(role, null, null, null, false, (_, _) => true, _ => { }, () => true);

        Assert.Equal(CastingPreference.Female, row.Preference);
        Assert.Equal(PreferenceSource.GenderTag, row.PreferenceSource);
        Assert.Equal("from the gender tag", row.SourceText);
    }

    [Fact]
    public async Task A_fresh_import_resets_the_casting_screen()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-import-reset");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "first.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.IsOtherAccentsEnabled = true;
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");

        workflow.Import(AnalysisFixtures.MergeEpub(caseDirectory, "second.epub"));
        casting.ResetForNewImport();

        Assert.Equal(4, casting.RoleRows.Count);
        Assert.All(workflow.ReadSnapshot().Cast.RoleStates, state => Assert.Null(state.Assignment));
        // The catalog survives the import, so the picker keeps its rows; only the active choice
        // and the accent broadening return to their defaults.
        Assert.NotEmpty(casting.Rows);
        Assert.All(casting.Rows, row => Assert.False(row.IsCurrentChoice));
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
}
