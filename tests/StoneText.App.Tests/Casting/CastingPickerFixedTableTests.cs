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
/// The picker as one fixed voice table: the offer is the catalog narrowed only by the accent
/// selection and the name filter, so every role sees the same rows in the same order. A role
/// change restates each row's one mark — held, reserved, out of the fallback role's scope, or an
/// unusable catalog voice — without rebuilding, hiding, or re-scrolling the table, and the title
/// names the selected role's current voice.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class CastingPickerFixedTableTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Sonia = new("edge", "en-GB-SoniaNeural");

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry providers)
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

    private static TtsProviderRegistry CastingRegistry() =>
        ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));

    private static CastingViewModel NewScreen(BookWorkflow workflow) =>
        new(workflow, CastingRegistry(), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

    private static BookWorkflow NewWorkflow(string name) =>
        AnalyzedWorkflow(WorkPaths.NewCaseDirectory(name), CastingRegistry());

    private static CastRoleRowViewModel RoleRow(CastingViewModel casting, CastRoleKind kind, string? characterId = null) =>
        casting.RoleRows.Single(row => row.Kind == kind && row.Role.CharacterId == characterId);

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static void MarshalInline(Action action) => action();

    private static async Task<(CastingViewModel Casting, BookWorkflow Workflow)> ReadyScreen(string name)
    {
        BookWorkflow workflow = NewWorkflow(name);
        CastingViewModel casting = NewScreen(workflow);
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        return (casting, workflow);
    }

    [Fact]
    public async Task A_role_switch_keeps_the_same_offer_and_only_restates_each_rows_one_mark()
    {
        (CastingViewModel casting, BookWorkflow workflow) = await ReadyScreen("picker-fixed-table-marks");
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.FallbackFemale);
        casting.SelectedRow = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.Equal(
            new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice),
            workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.FallbackFemale).Role)?.Assignment!.Voice);

        // Character 3's view of the table: the narrator's voice is in use, the fallback row's
        // voice is reserved, and the deprecated catalog voice is struck as unusable.
        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.Character, "3");
        VoiceReference[] offer = [.. casting.Rows.Select(row => row.Reference)];
        CastingRowViewModel[] offeredRows = [.. casting.Rows];
        Assert.Null(casting.SelectedRow);

        CastingRowViewModel held = Row(casting, "en-US-AriaNeural");
        Assert.Equal(VoiceMarkKind.Held, held.MarkKind);
        Assert.Equal("in use · Narrator", held.MarkText);
        Assert.False(held.IsStruck);
        Assert.True(held.IsSelectable);
        // The accent alone is no reason: a row with nothing to explain carries no tooltip.
        Assert.Null(held.ToolTipText);

        CastingRowViewModel reserved = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.Equal(VoiceMarkKind.Reserved, reserved.MarkKind);
        Assert.True(reserved.IsStruck);
        Assert.True(reserved.IsReserved);
        Assert.Equal("in use", reserved.MarkText);
        Assert.False(reserved.IsSelectable);
        Assert.False(reserved.SelectCommand.CanExecute(null));

        CastingRowViewModel unusable = Row(casting, "en-GB-SoniaNeural");
        Assert.Equal(VoiceMarkKind.Unavailable, unusable.MarkKind);
        Assert.True(unusable.IsStruck);
        Assert.Equal("", unusable.MarkText);
        Assert.False(unusable.IsSelectable);
        Assert.False(string.IsNullOrEmpty(unusable.MarkReason));
        Assert.Contains(unusable.MarkReason!, unusable.DetailText, StringComparison.Ordinal);
        Assert.Contains(unusable.MarkReason!, unusable.ToolTipText!, StringComparison.Ordinal);

        // The refusal is stated once, on the click that asks for it, and never repeated on a row.
        casting.SelectedRow = reserved;
        Assert.Contains(
            $"The voice phonon/{ScriptedProviderDescriptions.FemaleFallbackVoice} is reserved for the Fallback female role.",
            casting.AssignmentProblemText,
            StringComparison.Ordinal);
        Assert.All(casting.Rows, row => Assert.DoesNotContain("reserved for", row.MarkText, StringComparison.Ordinal));

        // Fallback female's view of the same table: an ordinary voice is out of that role's scope
        // and reads dimmed with no text, while the offer itself is unchanged.
        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.FallbackFemale);
        Assert.Equal(offer, casting.Rows.Select(row => row.Reference).ToArray());
        Assert.Equal(offeredRows, casting.Rows.ToArray());
        Assert.Same(Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice), casting.SelectedRow);
        CastingRowViewModel outOfScope = Row(casting, "en-US-AriaNeural");
        Assert.Equal(VoiceMarkKind.OutOfScope, outOfScope.MarkKind);
        Assert.True(outOfScope.IsOutOfScope);
        Assert.True(outOfScope.IsDimmed);
        Assert.Equal("", outOfScope.MarkText);
        Assert.False(outOfScope.IsSelectable);
        Assert.Equal("Only a female fallback voice can be picked.", casting.PickerScopeText);

        // And the narrator's view: the same rows, with the narrator's own voice eligible again
        // and the fallback voice now reserved.
        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.Narrator);
        Assert.Equal(offer, casting.Rows.Select(row => row.Reference).ToArray());
        Assert.Equal(offeredRows, casting.Rows.ToArray());
        CastingRowViewModel own = Row(casting, "en-US-AriaNeural");
        Assert.Same(own, casting.SelectedRow);
        Assert.Equal(VoiceMarkKind.Eligible, own.MarkKind);
        Assert.Equal("", own.MarkText);
        Assert.False(own.IsStruck);
        Assert.True(own.IsSelectable);
        Assert.Equal(VoiceMarkKind.Reserved, Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice).MarkKind);
        Assert.Equal("", casting.PickerScopeText);
    }

    [Fact]
    public async Task The_picker_title_names_the_selected_roles_current_voice()
    {
        CastingViewModel casting = (await ReadyScreen("picker-fixed-table-title")).Casting;
        CastRoleRowViewModel narrator = RoleRow(casting, CastRoleKind.Narrator);

        Assert.Equal("Assign a voice — Narrator · no voice", casting.PickerTitle);

        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        Assert.Equal("Assign a voice — Narrator · holds Aria", casting.PickerTitle);

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.UnknownSpeaker);
        Assert.Equal($"Assign a voice — Unknown speaker · no voice", casting.PickerTitle);

        casting.SelectedRoleRow = narrator;
        Assert.Equal("Assign a voice — Narrator · holds Aria", casting.PickerTitle);
    }

    [Fact]
    public async Task The_filters_narrow_the_offer_and_never_keep_a_held_or_current_voice()
    {
        (CastingViewModel casting, BookWorkflow workflow) = await ReadyScreen("picker-fixed-table-filter");
        casting.SelectedRow = Row(casting, "en-US-AriaNeural");
        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.UnknownSpeaker);

        casting.NameFilter = "ryan";

        // The narrator's held voice does not survive the name filter, and the assignment is
        // untouched: the filter governs the offer, never the cast.
        Assert.Equal(["en-GB-RyanNeural"], casting.Rows.Select(row => row.VoiceId).ToArray());
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.Narrator).Role)?.Assignment!.Voice);
        Assert.Equal("Assign a voice — Unknown speaker · no voice", casting.PickerTitle);

        casting.NameFilter = "";
        casting.IsOtherAccentsEnabled = true;
        Assert.Contains(Row(casting, "en-AU-NatashaNeural"), casting.Rows);
        casting.IsUsAccentEnabled = false;
        casting.IsUkAccentEnabled = false;

        // Only the unknown-accent bucket remains, so the US and UK rows are gone while the
        // assignment they name is still the narrator's.
        Assert.All(casting.Rows, row => Assert.Equal(VoiceAccent.Unknown, row.Accent));
        Assert.DoesNotContain(casting.Rows, row => row.Reference == Sonia);
        Assert.Equal(Aria, workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.Narrator).Role)?.Assignment!.Voice);
    }

    [Fact]
    public async Task A_click_on_a_reserved_voice_the_catalog_lost_reports_the_catalog_reason()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-mark-precedence");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var offline = new MutableCatalogProvider(ScriptedProviderDescriptions.FallbackVoices());
        var providers = new TtsProviderRegistry(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")), offline);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "cast.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers);
        var casting = TestViewModels.Casting(workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        casting.StopWarmup();

        // The fallback female row takes its voice while the service still lists it.
        VoiceReference fallbackVoice = new(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.FemaleFallbackVoice);
        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.FallbackFemale);
        casting.SelectedRow = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.Equal("", casting.AssignmentProblemText);

        // The service drops it, and the next catalog read lands the unusable fact.
        offline.MarkUnavailable(fallbackVoice, "The service no longer offers this voice.");
        await casting.RefreshAsync();
        casting.StopWarmup();

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.Character, "3");
        CastingRowViewModel lost = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.Equal(VoiceMarkKind.Unavailable, lost.MarkKind);
        Assert.True(lost.IsStruck);

        // Unavailable outranks reserved, so the click reports the catalog's own reason even though
        // the reservation would also refuse the voice.
        casting.SelectedRow = lost;
        Assert.Contains("no longer offers", casting.AssignmentProblemText, StringComparison.Ordinal);
        Assert.DoesNotContain("reserved for", casting.AssignmentProblemText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Custom_voices_survive_every_accent_box_turned_off_while_built_ins_still_filter()
    {
        (CastingViewModel casting, _) = await ReadyCustomScreen("picker-custom-accents");

        casting.IsUsAccentEnabled = false;
        casting.IsUkAccentEnabled = false;
        casting.IsOtherAccentsEnabled = false;

        // Custom rows bypass the accent selection; every built-in row on both providers leaves.
        Assert.Equal(["custom-cherie", "custom-noir"], casting.Rows.Select(row => row.VoiceId).ToArray());
        Assert.DoesNotContain(casting.Rows, row => row.Reference == Aria);
        Assert.DoesNotContain(casting.Rows, row => row.Reference == Sonia);
        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "phonon-native");
    }

    [Fact]
    public async Task A_child_voice_stays_in_the_picker_and_is_manually_assignable_to_an_adult_role()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-child-voice");
        var childCatalog = new TtsCatalogResult(
            [CustomRow("custom-kid", VoiceGender.Female, null, "A child voice.", VoiceAge.Child)],
            "fixture-child-catalog",
            DateTimeOffset.UnixEpoch);
        var phonon = ScriptedProviderDescriptions.OfflineCastingProvider(childCatalog);
        var providers = new TtsProviderRegistry(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")), phonon);
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        var casting = TestViewModels.Casting(workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // The narrator is no child role, yet the child-tagged custom voice stays offered and
        // hand-assignable: the age rule binds automatic casting only.
        CastingRowViewModel kid = Row(casting, "custom-kid");
        Assert.True(kid.IsSelectable);
        casting.SelectedRow = kid;

        Assert.Equal(
            new VoiceReference(ScriptedProviderDescriptions.WavProviderId, "custom-kid"),
            workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.Narrator).Role)?.Assignment!.Voice);
    }

    [Fact]
    public async Task A_custom_row_labels_its_raw_accent_code_and_falls_back_to_the_description()
    {
        CastingViewModel casting = (await ReadyCustomScreen("picker-custom-label")).Casting;

        CastingRowViewModel row = Row(casting, "custom-cherie");
        Assert.Equal("FR accent", row.AccentLabel);
        Assert.Equal("French seductress.", row.NoteText);
        Assert.Contains("FR accent", row.AccessibleName);
        // A custom row without a raw code keeps the unknown label.
        Assert.Equal("unknown accent", Row(casting, "custom-noir").AccentLabel);
    }

    [Fact]
    public async Task A_config_note_overrides_the_description_and_the_raw_code_answers_the_name_filter()
    {
        (string caseDirectory, TtsProviderRegistry providers) = CustomProviders("picker-custom-note");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "cast.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers);
        var document = TestSettings.Document(workflow.DataRoot);
        document.SetNote(new VoiceReference(ScriptedProviderDescriptions.WavProviderId, "custom-cherie"), "config note");
        var casting = TestViewModels.Casting(workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), document);
        await casting.RefreshAsync();
        casting.StopWarmup();

        CastingRowViewModel row = Row(casting, "custom-cherie");
        Assert.Equal("config note", row.NoteText);

        casting.NameFilter = "FR";

        Assert.Equal(["custom-cherie"], casting.Rows.Select(row => row.VoiceId).ToArray());
    }

    [Fact]
    public async Task The_name_filter_matches_a_custom_accent_label_not_only_its_description()
    {
        CastingViewModel casting = (await ReadyCustomScreen("picker-custom-accent-filter")).Casting;

        casting.NameFilter = "FR ACCENT";

        CastingRowViewModel row = Assert.Single(casting.Rows);
        Assert.Equal("custom-cherie", row.VoiceId);
        Assert.Equal("FR accent", row.AccentLabel);
    }

    private static TtsCatalogResult CustomPhononCatalog() => new(
        [
            CustomRow("custom-cherie", VoiceGender.Female, "FR", "French seductress."),
            CustomRow("custom-noir", VoiceGender.Male, null, null),
            BuiltinRow("phonon-native", VoiceGender.Female),
        ],
        "fixture-custom-catalog",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord CustomRow(
        string voiceId, VoiceGender gender, string? accentCode, string? description, VoiceAge age = VoiceAge.Unknown) => new(
            new VoiceReference(ScriptedProviderDescriptions.WavProviderId, voiceId),
            BuiltIn: false,
            voiceId,
            description,
            gender,
            VoiceAccent.Unknown,
            SourceRevision: "fixture-custom-catalog",
            Available: true,
            ProblemReason: null,
            AccentCode: accentCode,
            Age: age);

    private static VoiceCatalogRecord BuiltinRow(string voiceId, VoiceGender gender) => new(
        new VoiceReference(ScriptedProviderDescriptions.WavProviderId, voiceId),
        BuiltIn: true,
        voiceId,
        Description: null,
        gender,
        VoiceAccent.Us,
        SourceRevision: "fixture-custom-catalog",
        Available: true,
        ProblemReason: null);

    private static (string CaseDirectory, TtsProviderRegistry Providers) CustomProviders(string name)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(name);
        var phonon = ScriptedProviderDescriptions.OfflineCastingProvider(CustomPhononCatalog());
        var providers = new TtsProviderRegistry(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")), phonon);
        return (caseDirectory, providers);
    }

    private static async Task<(CastingViewModel Casting, BookWorkflow Workflow)> ReadyCustomScreen(string name)
    {
        (string caseDirectory, TtsProviderRegistry providers) = CustomProviders(name);
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "cast.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers);
        var casting = TestViewModels.Casting(workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        casting.StopWarmup();
        return (casting, workflow);
    }

    /// <summary>
    /// An offline provider whose catalog the test can change between reads, so a voice one role
    /// already holds can become unusable at the service without a new import.
    /// </summary>
    private sealed class MutableCatalogProvider(TtsCatalogResult catalog) : ITtsProvider
    {
        private TtsCatalogResult _catalog = catalog;

        public void MarkUnavailable(VoiceReference voice, string reason) =>
            _catalog = _catalog with
            {
                Records = [.. _catalog.Records.Select(record => record.Reference == voice
                    ? record with { Available = false, ProblemReason = reason }
                    : record)],
            };

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Wav;

        public TtsCatalogResult Catalog(CancellationToken cancellation) => _catalog;

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("A casting test never synthesizes.");
    }
}
