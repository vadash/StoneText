using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

public sealed class CarryOverScreenShellTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");
    private static readonly Action<Action> MarshalInline = action => action();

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

    private static MainWindowViewModel Model(BookWorkflow workflow) => new(
        workflow,
        TtsProviderRegistry.Empty,
        MarshalInline,
        TestSettings.For(workflow.DataRoot),
        new ScriptedPreviewPlayer(),
        TestSettings.Document(workflow.DataRoot));

    private static void Attach(BookWorkflow workflow, CarryOverSource source) =>
        workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);

    private static BookWorkflow Imported(string caseDirectory, AnalyzeRun analyze)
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
                new ScriptedProvider(Catalog(), NoSynthesis)));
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

    private static CarriedAssignment Automatic(string role, string voiceId) =>
        new(role, null, "edge", voiceId, "automatic");

    private static TtsCatalogResult Catalog() => new(
        [Record(Lena, "Lena")],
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
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A carry-over screen test never synthesizes.");
}
