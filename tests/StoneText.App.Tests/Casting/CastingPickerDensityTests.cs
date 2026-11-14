using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The picker's density at the ViewModel seam: one column per registry provider in registry
/// order, each split into a female section above a male section, with an unavailable provider's
/// column disabled in place; no-book audition rows without a role; and the name filter, which
/// matches case-insensitively on the display name or the accent label, persists across role
/// selection, and narrows the offer alone so a hidden assignment stands and the title names it.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastingPickerDensityTests
{
    private static BookWorkflow ImportedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) => throw new InvalidOperationException("the density slice never runs the analysis"),
            providers);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "density.epub"));
        return workflow;
    }

    private static BookWorkflow EmptyWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return BookWorkflowFixture.Open(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) => throw new InvalidOperationException("the density slice never runs the analysis"),
            providers);
    }

    private static CastingViewModel NewCasting(
        BookWorkflow workflow, TtsProviderRegistry providers, IPreviewPlayer player) =>
        new(workflow, providers, action => action(), player, TestSettings.Document(workflow.DataRoot));

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static void Retarget(CastingViewModel casting, CastRoleKind kind) =>
        casting.SelectedRoleRow = casting.RoleRows.Single(row => row.Kind == kind);

    private static TtsCatalogResult Catalog(
        string provider, params (string VoiceId, string DisplayName, VoiceGender Gender, VoiceAccent Accent)[] voices) => new(
        [.. voices.Select(voice => new VoiceCatalogRecord(
            new VoiceReference(provider, voice.VoiceId),
            BuiltIn: true,
            voice.DisplayName,
            Description: null,
            voice.Gender,
            voice.Accent,
            SourceRevision: "fixture-catalog-1",
            Available: true,
            ProblemReason: null))],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static TtsSynthesisResult WavReply(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
        File.WriteAllBytes(request.DestinationPath, []);
        return new TtsSynthesisResult(
            request.Voice, request.DestinationPath, ScriptedProviderDescriptions.WavFormat, 0.1);
    }

    private static ScriptedProvider ThreeVoiceProvider() => new(
        Catalog(
            ScriptedProviderDescriptions.WavProviderId,
            ("alpha-voice", "Alpha", VoiceGender.Female, VoiceAccent.Us),
            ("beta-voice", "Beta", VoiceGender.Male, VoiceAccent.Us),
            ("gamma-voice", "Gamma", VoiceGender.Female, VoiceAccent.Uk)),
        WavReply,
        ScriptedProviderDescriptions.Wav);

    [Fact]
    public async Task The_picker_keeps_one_column_per_provider_in_registry_order_when_one_cannot_run()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-density-slots");
        const string reason = "The Edge worker interpreter is missing: worker/edge/python.exe";
        var unavailableEdge = new ScriptedProvider(
            Catalog(EdgeProvider.ProviderId),
            (TtsSynthesisRequest _, TtsSynthesisSettings _, CancellationToken _) =>
                throw new NotSupportedException("A density test never synthesizes here."),
            ScriptedProviderDescriptions.Edge with { Available = false, AvailabilityReason = reason });
        var offline = new ScriptedProvider(
            Catalog(
                ScriptedProviderDescriptions.WavProviderId,
                ("phonon-female", "Phonon Female", VoiceGender.Female, VoiceAccent.Us),
                ("phonon-male", "Phonon Male", VoiceGender.Male, VoiceAccent.Us)),
            WavReply,
            ScriptedProviderDescriptions.Wav);
        var third = new ScriptedProvider(
            Catalog(
                "third",
                ("third-female", "Third Female", VoiceGender.Female, VoiceAccent.Us),
                ("third-male", "Third Male", VoiceGender.Male, VoiceAccent.Us)),
            WavReply,
            ScriptedProviderDescriptions.Wav with { ProviderId = "third" });
        var providers = new TtsProviderRegistry(unavailableEdge, offline, third);
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = NewCasting(workflow, providers, new ScriptedPreviewPlayer());

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // Three providers, one column each, in registry order whatever their state.
        Assert.Equal(
            ["edge", "phonon", "third"],
            casting.PickerColumns.Select(column => column.Provider).ToArray());
        Assert.Equal(
            ["Edge", "Phonon", "Third"],
            casting.PickerColumns.Select(column => column.Title).ToArray());
        // Every column keeps its two sections in the fixed order: female above male.
        Assert.All(casting.PickerColumns, column =>
        {
            Assert.Equal(
                ["female", "male"],
                column.Sections.Select(section => section.GenderWord).ToArray());
            Assert.False(column.Female.IsMale);
            Assert.True(column.Male.IsMale);
        });
        // The unavailable provider's column stays in place, disabled and empty, with its own reason.
        CastingPickColumnViewModel unavailable = casting.PickerColumns[0];
        Assert.False(unavailable.IsAvailable);
        Assert.False(unavailable.IsEnabled);
        Assert.Equal("Unavailable: " + reason, unavailable.UnavailableReason);
        Assert.All(unavailable.Sections, section => Assert.Empty(section.Rows));
        Assert.All(casting.PickerColumns.Skip(1), column =>
        {
            Assert.True(column.IsEnabled);
            Assert.Equal("", column.UnavailableReason);
        });
    }

    [Fact]
    public async Task A_screen_without_a_book_prompts_for_import_and_offers_audition_rows()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-density-no-book");
        var provider = new ScriptedProvider(
            Catalog(
                ScriptedProviderDescriptions.WavProviderId,
                ("audition-female", "Audition Female", VoiceGender.Female, VoiceAccent.Us)),
            WavReply,
            ScriptedProviderDescriptions.Wav);
        var providers = new TtsProviderRegistry(provider);
        BookWorkflow workflow = EmptyWorkflow(caseDirectory, providers);
        var player = new ScriptedPreviewPlayer();
        var casting = NewCasting(workflow, providers, player);

        Assert.False(casting.HasImport);
        Assert.True(casting.ShowRoleListPrompt);
        Assert.Equal("Import a book to cast", casting.RoleListPromptText);
        Assert.Empty(casting.RoleRows);
        Assert.Empty(casting.Rows);

        await casting.StartupRefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // The role list stays empty with its prompt, and the catalog rows are offered for
        // audition only: no current choice, no hold, and no selection without a role.
        Assert.Empty(casting.RoleRows);
        Assert.True(casting.ShowRoleListPrompt);
        CastingRowViewModel row = Assert.Single(casting.Rows);
        Assert.Equal("audition-female", row.VoiceId);
        Assert.False(row.IsSelectable);
        Assert.False(row.IsCurrentChoice);
        Assert.Equal(VoiceMarkKind.Eligible, row.MarkKind);
        Assert.Equal("", row.MarkText);
        Assert.True(row.PlayCommand.CanExecute(null));

        // The preview needs no book: the audition synthesized and the player opened the entry.
        await casting.PreviewAsync(row);

        Assert.Single(player.OpenedPaths);
    }

    [Fact]
    public async Task The_name_filter_matches_name_or_accent_case_insensitively_and_trims()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-density-name-filter");
        var providers = new TtsProviderRegistry(ThreeVoiceProvider());
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = NewCasting(workflow, providers, new ScriptedPreviewPlayer());
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        Assert.False(casting.ClearNameFilterCommand.CanExecute(null));

        // Case-insensitive substring of the display name.
        casting.NameFilter = "BET";
        Assert.Equal(["beta-voice"], casting.Rows.Select(row => row.VoiceId).ToArray());

        // The filter is trimmed before it matches.
        casting.NameFilter = "  alpha  ";
        Assert.Equal(["alpha-voice"], casting.Rows.Select(row => row.VoiceId).ToArray());

        // The accent label is the filter's other key.
        casting.NameFilter = "UK ACCENT";
        Assert.Equal(["gamma-voice"], casting.Rows.Select(row => row.VoiceId).ToArray());

        Assert.True(casting.ClearNameFilterCommand.CanExecute(null));
        casting.ClearNameFilterCommand.Execute(null);

        Assert.Equal("", casting.NameFilter);
        Assert.Equal(
            ["alpha-voice", "gamma-voice", "beta-voice"],
            casting.Rows.Select(row => row.VoiceId).ToArray());
        Assert.False(casting.ClearNameFilterCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_name_filter_survives_a_role_selection()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-density-filter-persists");
        var providers = new TtsProviderRegistry(ThreeVoiceProvider());
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = NewCasting(workflow, providers, new ScriptedPreviewPlayer());
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.NameFilter = "alpha";

        CastRoleRowViewModel target = casting.RoleRows.Single(row => row.Kind == CastRoleKind.UnknownSpeaker);
        casting.SelectedRoleRow = target;

        Assert.Equal("alpha", casting.NameFilter);
        Assert.Equal(["alpha-voice"], casting.Rows.Select(row => row.VoiceId).ToArray());
        Assert.Equal($"Assign a voice — {target.DisplayName} · no voice", casting.PickerTitle);
    }

    [Fact]
    public async Task The_name_filter_hides_the_selected_roles_own_choice_and_the_title_names_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-density-kept-own-choice");
        var providers = new TtsProviderRegistry(ThreeVoiceProvider());
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = NewCasting(workflow, providers, new ScriptedPreviewPlayer());
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.SelectedRow = Row(casting, "alpha-voice");
        Assert.True(Row(casting, "alpha-voice").IsCurrentChoice);

        casting.NameFilter = "beta";

        // The filter narrows the offer alone: the current voice is gone from the table, its
        // assignment stands, and the title names what the table no longer shows.
        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "alpha-voice");
        Assert.Equal(
            new VoiceReference(ScriptedProviderDescriptions.WavProviderId, "alpha-voice"),
            workflow.ReadSnapshot().Cast.StateOf(casting.RoleRows[0].Role)?.Assignment!.Voice);
        Assert.Contains("· holds Alpha", casting.PickerTitle, StringComparison.Ordinal);
        Assert.Contains(Row(casting, "beta-voice"), casting.Rows);
        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "gamma-voice");
    }

    [Fact]
    public async Task The_name_filter_hides_a_held_voice_without_touching_its_holder()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-density-kept-held-voice");
        var providers = new TtsProviderRegistry(ThreeVoiceProvider());
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = NewCasting(workflow, providers, new ScriptedPreviewPlayer());
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastRoleRowViewModel narrator = casting.RoleRows.Single(row => row.Kind == CastRoleKind.Narrator);
        casting.SelectedRow = Row(casting, "alpha-voice");

        // Retarget the picker to another role, so the narrator's voice is held by another role,
        // then filter it out by name.
        Retarget(casting, CastRoleKind.UnknownSpeaker);
        casting.NameFilter = "beta";

        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "alpha-voice");
        // The filter is a display narrowing only: the narrator still holds the voice, and the
        // selected role's title says it holds no voice of its own.
        Assert.Equal(
            new VoiceReference(ScriptedProviderDescriptions.WavProviderId, "alpha-voice"),
            workflow.ReadSnapshot().Cast.StateOf(narrator.Role)?.Assignment!.Voice);
        Assert.Contains("· no voice", casting.PickerTitle, StringComparison.Ordinal);
    }
}
