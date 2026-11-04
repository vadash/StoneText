using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Import;

/// <summary>
/// A dropped EPUB is an Import under the Import button's one gate, and every refusal is one
/// visible in-window line instead of a dialog: the payload is refused by kind, the book gates by
/// lock, analysis, and import, and a failed import puts its own message on the same line.
/// </summary>
public sealed class DropImportTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    private static string NewDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string TwoChapterEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Chapter 1 body")
            .AddChapter("Text/ch02.xhtml", "Chapter 2 body")
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "book.epub");
    }

    [Fact]
    public async Task A_single_dropped_epub_imports_like_the_import_button()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("drop-import-single");
        string epub = TwoChapterEpub(caseDirectory);
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await model.DropAsync([epub]);

        Assert.Equal(
            ["Text/ch01.xhtml", "Text/ch02.xhtml"],
            workflow.ReadSnapshot().Chapters.Select(chapter => chapter.SourceHref));
        Assert.Equal(2, model.Rows.Count);
        Assert.False(model.HasBookFailure);
        Assert.Equal("", model.BookFailureText);
    }

    [Fact]
    public async Task A_non_epub_drop_is_refused_and_leaves_the_live_book_unchanged()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("drop-import-not-epub");
        string epub = TwoChapterEpub(caseDirectory);
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await model.ImportPathAsync(epub);
        string conversionId = workflow.ReadSnapshot().Import!.ConversionId;
        string textFile = Path.Combine(caseDirectory, "notes.txt");
        File.WriteAllText(textFile, "Plain text is not a book.");

        await model.DropAsync([textFile]);

        Assert.Equal("Drop an EPUB file; other files cannot be imported.", model.BookFailureText);
        Assert.True(model.HasBookFailure);
        Assert.Equal(conversionId, workflow.ReadSnapshot().Import!.ConversionId);
    }

    [Fact]
    public async Task A_two_epub_drop_is_refused_with_the_single_file_reason()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("drop-import-two");
        string first = TwoChapterEpub(caseDirectory);
        string second = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Another body")
            .Build(caseDirectory, "other.epub");
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await model.DropAsync([first, second]);

        Assert.Equal("Drop one EPUB file at a time.", model.BookFailureText);
        Assert.True(model.HasBookFailure);
        Assert.Null(workflow.ReadSnapshot().Import);
    }

    [Fact]
    public async Task An_empty_drop_payload_changes_nothing_and_shows_no_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("drop-import-empty");
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await model.DropAsync([]);

        Assert.False(model.HasBookFailure);
        Assert.Null(workflow.ReadSnapshot().Import);
    }

    [Fact]
    public async Task A_drop_during_a_book_lock_names_the_lock_and_changes_nothing()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("drop-import-locked"), commits: 1);
        var model = new MainWindowViewModel(ready.Workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));
        BookSnapshot before = ready.Workflow.ReadSnapshot();
        string epub = TwoChapterEpub(WorkPaths.NewCaseDirectory("drop-import-locked-source"));

        await model.DropAsync([epub]);

        Assert.StartsWith("Import refused: ", model.BookFailureText);
        Assert.Contains("unfinished conversion", model.BookFailureText);
        BookSnapshot after = ready.Workflow.ReadSnapshot();
        Assert.Equal(before.Import!.ConversionId, after.Import!.ConversionId);
        Assert.Equal(before.Conversion.CompletedChunks, after.Conversion.CompletedChunks);
    }

    [Fact]
    public void ImportRefusalFor_names_the_analysis_before_the_import()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("drop-import-refusal-order")));
        BookSnapshot idle = workflow.ReadSnapshot();

        Assert.Null(MainWindowViewModel.ImportRefusalFor(idle, importing: false));
        Assert.Equal(
            "Import refused: an import is already running.",
            MainWindowViewModel.ImportRefusalFor(idle, importing: true));
        Assert.Equal(
            "Import refused: an analysis is running; wait for it to finish or cancel it.",
            MainWindowViewModel.ImportRefusalFor(idle with { AnalysisInFlight = true }, importing: true));
    }

    [Fact]
    public async Task ImportRefusalFor_names_the_lock_before_the_analysis_and_the_import()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("drop-import-refusal-locked"), commits: 1);

        string? refusal = MainWindowViewModel.ImportRefusalFor(
            ready.Workflow.ReadSnapshot() with { AnalysisInFlight = true }, importing: true);

        Assert.NotNull(refusal);
        Assert.StartsWith("Import refused: ", refusal);
        Assert.Contains("unfinished conversion", refusal);
    }

    [Fact]
    public async Task A_failed_import_puts_its_message_on_the_visible_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("drop-import-failed");
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        string missing = Path.Combine(caseDirectory, "missing.epub");

        await model.DropAsync([missing]);

        Assert.True(model.HasBookFailure);
        Assert.Contains("EPUB file not found", model.BookFailureText);
        Assert.Contains(missing, model.BookFailureText);
        Assert.Null(workflow.ReadSnapshot().Import);
    }
}
