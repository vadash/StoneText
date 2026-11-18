using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The one automatic move to Carry-over at the view-model seam: the first analysis that applied a
/// carried layer for the current book shows its report, a repeat carrying analysis leaves the user
/// on the screen they chose, and a fresh import gives the next book its own single move. Every
/// fixture runs a real import through the model and a scripted analysis, so the rows under test are
/// the ones the workflow actually applied.
/// </summary>
public sealed class CarryOverScreenSwitchTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");
    private static readonly VoiceReference Mira = new("edge", "en-US-MiraNeural");
    private static readonly VoiceReference Nova = new("edge", "en-US-NovaNeural");
    private static readonly VoiceReference Ivy = new("edge", "en-US-IvyNeural");

    private static readonly Action<Action> MarshalInline = action => action();

    [Fact]
    public async Task The_first_carrying_analysis_moves_the_book_screen_to_carryover_with_its_rows()
    {
        (MainWindowViewModel model, BookWorkflow workflow) = await ImportedModelAsync(
            WorkPaths.NewCaseDirectory("carryover-switch-first"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        Assert.Equal(AppScreen.Book, model.ActiveScreen);

        await model.AnalyzeAsync();

        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);
        Assert.True(model.IsCarryOverActive);
        Assert.NotEmpty(model.CarryOverRows);
        Assert.True(model.HasCarryOverSummary);
        Assert.Equal("From first.json", model.CarryOverScreenSourceText);
    }

    /// <summary>
    /// The workflow refuses a second analysis of one conversion, so the repeat carrying case is
    /// exercised at the step the success block calls: with the switch spent, the step leaves the
    /// user where they are and the next visit still reads the layer as it stands now.
    /// </summary>
    [Fact]
    public async Task A_repeat_carrying_publish_after_the_one_switch_leaves_the_user_on_review()
    {
        (MainWindowViewModel model, BookWorkflow workflow) = await ImportedModelAsync(
            WorkPaths.NewCaseDirectory("carryover-switch-repeat"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        await model.AnalyzeAsync();
        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);

        model.ShowScreen(AppScreen.Review);
        BookSnapshot book = workflow.ReadSnapshot();
        workflow.AssignVoice(book.Cast.Roles.Single(role => role.RoleKey == "2"), Mira, CastingChoices.None);

        model.AfterCarryOverAnalysis();

        Assert.Equal(AppScreen.Review, model.ActiveScreen);

        model.ShowScreen(AppScreen.CarryOver);

        // A manual choice of another voice replaced the carried one, so the row and its hint left
        // the layer and the screen lists none of them.
        Assert.Empty(model.CarryOverRows);
        Assert.Equal(
            "0 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice",
            model.CarryOverSummaryText);
    }

    [Fact]
    public async Task The_first_carrying_analysis_moves_even_when_the_user_moved_to_settings()
    {
        (MainWindowViewModel model, BookWorkflow workflow) = await ImportedModelAsync(
            WorkPaths.NewCaseDirectory("carryover-switch-settings"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        model.ShowScreen(AppScreen.Settings);

        await model.AnalyzeAsync();

        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);
    }

    [Fact]
    public async Task The_first_carrying_analysis_refreshes_carryover_when_the_user_already_moved_there()
    {
        using var release = new ManualResetEventSlim();
        (MainWindowViewModel model, BookWorkflow workflow) = await ImportedModelAsync(
            WorkPaths.NewCaseDirectory("carryover-switch-active"),
            (_, token, _, _) =>
            {
                while (!release.IsSet && !token.IsCancellationRequested)
                    Thread.Sleep(5);
                return AnalysisResult.FromJson(
                    "{\"characters\":[" + Character("2", "Tom", passageCount: 5) + "]}",
                    "inline");
            });
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));

        Task run = model.AnalyzeAsync();
        model.ShowScreen(AppScreen.CarryOver);
        release.Set();
        await run;

        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);
        Assert.NotEmpty(model.CarryOverRows);
    }

    [Fact]
    public async Task Navigation_stays_free_after_the_one_switch()
    {
        (MainWindowViewModel model, BookWorkflow workflow) = await ImportedModelAsync(
            WorkPaths.NewCaseDirectory("carryover-switch-navigation"),
            AnalysisOf(Character("2", "Tom", passageCount: 5)));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        await model.AnalyzeAsync();
        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);

        model.ShowScreen(AppScreen.Book);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.IsBookActive);
        Assert.False(model.IsCarryOverActive);
    }

    [Fact]
    public async Task A_fresh_import_earns_the_next_book_its_own_switch()
    {
        int analyses = 0;
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-switch-rearm");
        (MainWindowViewModel model, BookWorkflow workflow) = await ImportedModelAsync(
            caseDirectory,
            (_, _, _, _) => AnalysisResult.FromJson(
                "{\"characters\":[" + Character("2", "Tom", passageCount: analyses++ == 0 ? 5 : 9) + "]}",
                "inline"));
        Attach(workflow, Source("first.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        await model.AnalyzeAsync();
        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);

        string secondEpub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello again.\"")
            .Build(caseDirectory, "second.epub");
        await model.ImportPathAsync(secondEpub);
        Attach(workflow, Source("second.json", [("1", "Tom")], Automatic("1", Lena.VoiceId)));
        model.ShowScreen(AppScreen.Book);

        await model.AnalyzeAsync();

        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);
        Assert.Equal("Tom · 9", Assert.Single(model.CarryOverRows).ThisBookText);
        Assert.Equal("From second.json", model.CarryOverScreenSourceText);
    }

    private static async Task<(MainWindowViewModel Model, BookWorkflow Workflow)> ImportedModelAsync(
        string caseDirectory,
        AnalyzeRun analyze)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        BookWorkflow workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            analyze,
            ScriptedProviderDescriptions.CastingRegistry(
                new ScriptedProvider(Catalog(), NoSynthesis)));
        workflow.RefreshCatalog(CancellationToken.None);
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot))
        {
            PickEpubPath = () => epub,
        };
        await model.ImportAsync();
        return (model, workflow);
    }

    private static void Attach(BookWorkflow workflow, CarryOverSource source) =>
        workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);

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
