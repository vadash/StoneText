using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Carry-over rail entry and screen at the view-model seam: the entry is greyed exactly while
/// no source is attached, the rail line names the source state, and the screen reports one applied
/// layer without ever editing the cast. The Review screen's one primary action continues to
/// Casting without a carry-over source. The fixtures run a real import, attach a source, and run a
/// scripted analysis, so the rows under test are the ones the workflow actually applied.
/// </summary>
public sealed class CarryOverScreenShellTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");
    private static readonly VoiceReference Mira = new("edge", "en-US-MiraNeural");
    private static readonly VoiceReference Nova = new("edge", "en-US-NovaNeural");
    private static readonly VoiceReference Ivy = new("edge", "en-US-IvyNeural");

    private static readonly Action<Action> MarshalInline = action => action();

    private static MainWindowViewModel Model(BookWorkflow workflow) => new(
        workflow,
        TtsProviderRegistry.Empty,
        MarshalInline,
        TestSettings.For(workflow.DataRoot),
        new ScriptedPreviewPlayer(),
        TestSettings.Document(workflow.DataRoot));

    [Fact]
    public void A_book_without_a_source_greys_the_rail_entry_and_asks_for_a_source()
    {
        BookWorkflow workflow = Imported(WorkPaths.NewCaseDirectory("carryover-shell-no-source"), AnalysisOf("Tom"));
        var model = Model(workflow);

        Assert.False(model.ShowCarryOverCommand.CanExecute(null));

        model.ShowScreen(AppScreen.CarryOver);

        Assert.True(model.IsCarryOverActive);
        Assert.Equal("No previous cast", model.CarryOverScreenStatus);
        Assert.Equal("Attach a carry-over source on the Book screen to match characters.", model.CarryOverNoticeText);
        Assert.True(model.HasCarryOverNotice);
        Assert.Equal("", model.CarryOverScreenSourceText);
        Assert.False(model.HasCarryOverSummary);
        Assert.Empty(model.CarryOverRows);
    }

    [Fact]
    public void Review_primary_continues_to_casting_without_a_source()
    {
        BookWorkflow workflow = Imported(WorkPaths.NewCaseDirectory("review-primary-no-source"), AnalysisOf("Tom"));
        var model = Model(workflow);
        model.ShowReviewCommand.Execute(null);

        Assert.True(model.IsReviewActive);
        Assert.False(model.ShowCarryOverCommand.CanExecute(null));
        Assert.True(model.ReviewPrimaryCommand.CanExecute(null));

        model.ReviewPrimaryCommand.Execute(null);

        Assert.Equal(AppScreen.Casting, model.ActiveScreen);
        Assert.False(model.ShowCarryOverCommand.CanExecute(null));
    }

    [Fact]
    public void Attaching_a_source_enables_the_entry_and_the_screen_names_the_file_before_analysis()
    {
        BookWorkflow workflow = Imported(WorkPaths.NewCaseDirectory("carryover-shell-attach"), AnalysisOf("Tom"));
        var model = Model(workflow);
        Assert.False(model.ShowCarryOverCommand.CanExecute(null));

        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));

        Assert.True(model.ShowCarryOverCommand.CanExecute(null));
        model.ShowCarryOverCommand.Execute(null);

        Assert.True(model.IsCarryOverActive);
        Assert.Equal("From first.json", model.CarryOverScreenSourceText);
        Assert.Equal("Not matched yet", model.CarryOverScreenStatus);
        Assert.Equal("Analyze the book to match characters.", model.CarryOverNoticeText);
        Assert.False(model.HasCarryOverSummary);
        Assert.Equal("", model.CarryOverSummaryText);
        Assert.Empty(model.CarryOverRows);
    }

    [Fact]
    public void A_failed_analysis_says_it_has_not_succeeded()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-failed"),
            (_, _, _, _) => throw new AnalysisFailedException("The model did not answer.", AnalysisFailureKind.WorkerReported));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));

        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        var model = Model(workflow);
        model.ShowScreen(AppScreen.CarryOver);

        Assert.Equal("The analysis has not succeeded.", model.CarryOverNoticeText);
        Assert.False(model.HasCarryOverSummary);
        Assert.Empty(model.CarryOverRows);
        Assert.Equal("Not matched yet", model.CarryOverScreenStatus);
    }

    [Fact]
    public void A_carrying_analysis_shows_the_projection_rows_and_the_exact_summary()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-carried"),
            AnalysisOf(Character("2", "Tom", passageCount: 5), Character("3", "Anna", passageCount: 4)));
        Attach(workflow, Source(
            "first.json",
            [("1", "Tom"), ("2", "Anna")],
            Automatic("1", Lena.VoiceId),
            Manual("2", Mira.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);

        model.ShowCarryOverCommand.Execute(null);

        Assert.Equal("1 kept · 0 moved", model.CarryOverScreenStatus);
        Assert.True(model.HasCarryOverSummary);
        Assert.Equal(
            "1 kept · 0 moved · 0 dropped · 1 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        Assert.False(model.HasCarryOverNotice);
        Assert.Equal("", model.CarryOverNoticeText);
        Assert.Equal("From first.json", model.CarryOverScreenSourceText);

        CarryOverRow[] rows = [.. model.CarryOverRows];
        Assert.Equal(2, rows.Length);
        AssertRow(rows[0], "Tom · 5", "Tom · 1", "exact", "Edge-Lena", "kept");
        AssertRow(rows[1], "Anna · 4", "Anna · 1", "exact", "Edge-Mira", "yours");
    }

    [Fact]
    public void The_screen_renders_the_snapshot_of_its_visit_and_the_next_visit_reads_the_new_analysis()
    {
        int analyses = 0;
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-shell-visit");
        BookWorkflow workflow = Imported(
            caseDirectory,
            (_, _, _, _) => AnalysisResult.FromJson(
                "{\"characters\":[" + Character("2", "Tom", passageCount: analyses++ == 0 ? 5 : 9) + "]}",
                "inline"));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);

        model.ShowScreen(AppScreen.CarryOver);

        AssertRow(Assert.Single(model.CarryOverRows), "Tom · 5", "Tom · 1", "exact", "Edge-Lena", "kept");
        Assert.Equal(
            "1 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        Assert.Equal("From first.json", model.CarryOverScreenSourceText);
        Assert.False(model.HasCarryOverNotice);

        string secondEpub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello again.\"")
            .Build(caseDirectory, "second.epub");
        workflow.Import(secondEpub);
        Attach(workflow, Source("second.json", [("9", "Nobody")], Automatic("9", Lena.VoiceId)));
        workflow.Analyze();

        Assert.Equal("0 kept · 0 moved", model.CarryOverScreenStatus);
        AssertRow(Assert.Single(model.CarryOverRows), "Tom · 5", "Tom · 1", "exact", "Edge-Lena", "kept");
        Assert.Equal(
            "1 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        Assert.Equal("From first.json", model.CarryOverScreenSourceText);
        Assert.False(model.HasCarryOverNotice);

        model.ShowScreen(AppScreen.Book);
        model.ShowScreen(AppScreen.CarryOver);

        Assert.Empty(model.CarryOverRows);
        Assert.Equal(
            "0 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        Assert.Equal("From second.json", model.CarryOverScreenSourceText);
        Assert.Equal("No character name matched the source.", model.CarryOverNoticeText);
        Assert.True(model.HasCarryOverNotice);
    }

    [Fact]
    public void A_voice_changed_after_the_analysis_reads_as_moved_and_the_rail_names_it()
    {
        var banned = new HashSet<VoiceReference>();
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-moved"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)),
            excludedVoices: () => banned);
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        workflow.Analyze();
        AssignStaticVoices(workflow);
        banned.Add(Lena);
        workflow.Randomize(new CastingChoices(new AccentSelection(Us: true, Uk: true, Other: false)) { Banned = banned });
        var model = Model(workflow);

        model.ShowScreen(AppScreen.CarryOver);

        Assert.Equal("0 kept · 1 moved", model.CarryOverScreenStatus);
        CarryOverRow row = Assert.Single(model.CarryOverRows);
        AssertRow(row, "Tom · 5", "Tom · 1", "exact", "Edge-Lena", "moved");
    }

    [Fact]
    public void A_source_that_matches_no_name_keeps_the_summary_and_says_so()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-no-match"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("9", "Nobody")], Automatic("9", Lena.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);

        model.ShowScreen(AppScreen.CarryOver);

        Assert.Equal("No character name matched the source.", model.CarryOverNoticeText);
        Assert.True(model.HasCarryOverSummary);
        Assert.Equal(
            "0 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        Assert.Empty(model.CarryOverRows);
        Assert.Equal("0 kept · 0 moved", model.CarryOverScreenStatus);
    }

    [Fact]
    public void A_layer_whose_every_row_is_minor_keeps_its_summary_and_shows_no_notice()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-minor"),
            AnalysisOf(Character("2", "Tom", passageCount: 1)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);

        model.ShowScreen(AppScreen.CarryOver);

        Assert.False(model.HasCarryOverNotice);
        Assert.Equal("", model.CarryOverNoticeText);
        Assert.True(model.HasCarryOverSummary);
        Assert.Equal(
            "0 kept · 0 moved · 0 dropped · 0 yours · 1 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        Assert.Empty(model.CarryOverRows);
    }

    [Fact]
    public void Drop_and_restore_commands_repaint_rows_summary_and_rail()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-drop"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);
        model.ShowScreen(AppScreen.CarryOver);
        Assert.Equal("1 kept · 0 moved", model.CarryOverScreenStatus);

        CarryOverRow kept = Assert.Single(model.CarryOverRows);
        Assert.True(kept.CanDrop);
        model.DropCarriedVoiceCommand.Execute(kept.RoleKey);

        Assert.Equal("0 kept · 0 moved", model.CarryOverScreenStatus);
        Assert.Equal(
            "0 kept · 0 moved · 1 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        CarryOverRow dropped = Assert.Single(model.CarryOverRows);
        Assert.Equal("dropped", dropped.StateText);
        Assert.Equal("—", dropped.VoiceText);
        Assert.True(dropped.CanRestore);

        model.RestoreCarriedVoiceCommand.Execute(dropped.RoleKey);

        Assert.Equal("1 kept · 0 moved", model.CarryOverScreenStatus);
        Assert.Equal(
            "1 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        AssertRow(Assert.Single(model.CarryOverRows), "Tom · 5", "Tom · 1", "exact", "Edge-Lena", "kept");
    }

    [Fact]
    public void Drop_and_restore_of_a_carried_manual_row_return_it_to_yours()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-drop-yours"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Manual("1", Mira.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);
        model.ShowScreen(AppScreen.CarryOver);
        AssertRow(Assert.Single(model.CarryOverRows), "Tom · 5", "Tom · 1", "exact", "Edge-Mira", "yours");

        model.DropCarriedVoiceCommand.Execute("2");

        Assert.Equal(
            "0 kept · 0 moved · 1 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        AssertRow(Assert.Single(model.CarryOverRows), "Tom · 5", "Tom · 1", "exact", "—", "dropped");

        model.RestoreCarriedVoiceCommand.Execute("2");

        Assert.Equal(
            "0 kept · 0 moved · 0 dropped · 1 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        AssertRow(Assert.Single(model.CarryOverRows), "Tom · 5", "Tom · 1", "exact", "Edge-Mira", "yours");
    }

    [Fact]
    public void Drop_and_restore_repaint_the_casting_role_rows()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-casting-rows"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Manual("1", Mira.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);

        string held = Assert.Single(model.Casting.RoleRows, candidate => candidate.Role.RoleKey == "2").AssignmentText;
        Assert.NotEqual("not chosen", held);

        model.DropCarriedVoiceCommand.Execute("2");

        Assert.Equal("not chosen", Assert.Single(model.Casting.RoleRows, candidate => candidate.Role.RoleKey == "2").AssignmentText);

        model.RestoreCarriedVoiceCommand.Execute("2");

        Assert.Equal(held, Assert.Single(model.Casting.RoleRows, candidate => candidate.Role.RoleKey == "2").AssignmentText);
    }

    [Fact]
    public void Replacing_the_only_carried_voice_keeps_the_summary_and_claims_no_missing_match()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-replaced"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        workflow.Analyze();
        var model = Model(workflow);
        model.ShowScreen(AppScreen.CarryOver);
        Assert.Single(model.CarryOverRows);

        BookSnapshot book = workflow.ReadSnapshot();
        workflow.AssignVoice(book.Cast.Roles.Single(role => role.RoleKey == "2"), Mira, CastingChoices.None);
        model.ShowScreen(AppScreen.Book);
        model.ShowScreen(AppScreen.CarryOver);

        Assert.Empty(model.CarryOverRows);
        Assert.True(model.HasCarryOverSummary);
        Assert.Equal(
            "0 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
        Assert.False(model.HasCarryOverNotice);
        Assert.Equal("", model.CarryOverNoticeText);
    }

    private static void AssertRow(
        CarryOverRow row,
        string thisBook,
        string previousBook,
        string match,
        string voice,
        string state)
    {
        Assert.Equal(thisBook, row.ThisBookText);
        Assert.Equal(previousBook, row.PreviousBookText);
        Assert.Equal(match, row.MatchText);
        Assert.Equal(voice, row.VoiceText);
        Assert.Equal(state, row.StateText);
    }

    private static void AssignStaticVoices(BookWorkflow workflow)
    {
        BookSnapshot book = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(book, CastRoleKind.Narrator), Mira, CastingChoices.None);
        workflow.AssignVoice(Role(book, CastRoleKind.UnknownSpeaker), Nova, CastingChoices.None);
        workflow.AssignVoice(Role(book, CastRoleKind.FallbackFemale), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.FemaleFallbackVoice), CastingChoices.None);
        workflow.AssignVoice(Role(book, CastRoleKind.FallbackMale), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.MaleFallbackVoice), CastingChoices.None);
    }

    private static CastRole Role(BookSnapshot book, CastRoleKind kind) =>
        book.Cast.Roles.Single(role => role.Kind == kind);

    private static void Attach(BookWorkflow workflow, CarryOverSource source) =>
        workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);

    private static BookWorkflow Imported(
        string caseDirectory,
        AnalyzeRun analyze,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        var workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            analyze,
            providers: ScriptedProviderDescriptions.CastingRegistry(
                new ScriptedProvider(Catalog(), NoSynthesis)),
            excludedVoices: excludedVoices);
        workflow.RefreshCatalog(CancellationToken.None);
        return workflow;
    }

    private static AnalyzeRun AnalysisOf(params string[] characters) => (_, _, _, _) =>
        AnalysisResult.FromJson("{\"characters\":[" + string.Join(",", characters) + "]}", "inline");

    private static string Character(string id, string name, int passageCount = 1) =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{name}}","passage_count":{{passageCount}},"pronouns":{},"spans":[]}
        """;

    private static CarryOverSource Source(
        string fileName,
        (string Id, string Name)[] characters,
        params CarriedAssignment[] assignments) =>
        new(
            fileName,
            [.. characters.Select(character => new CarriedCharacter(character.Id, character.Name, [], "Unrestricted", 1))],
            assignments);

    private static CarriedAssignment Manual(string role, string voiceId) =>
        new(role, null, "edge", voiceId, "manual");

    private static CarriedAssignment Automatic(string role, string voiceId) =>
        new(role, null, "edge", voiceId, "automatic");

    private static TtsCatalogResult Catalog() => new(
        [Record(Lena, "Lena"), Record(Mira, "Mira"), Record(Nova, "Nova"), Record(Ivy, "Ivy")],
        "fixture-catalog",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(VoiceReference voice, string name) => new(
        voice,
        BuiltIn: true,
        name,
        Description: null,
        VoiceGender.Unknown,
        VoiceAccent.Us,
        SourceRevision: "fixture-catalog",
        Available: true,
        ProblemReason: null);

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        throw new NotSupportedException("A carry-over screen test never synthesizes.");
}
