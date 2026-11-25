using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

public sealed partial class BookWorkflowImportTests
{
    [Fact]
    public void Import_calls_Calibre_once_and_persists_text_and_chapter_index()
    {
        const string text = "Chapter 1 Start\n\nHello.\n\n\"Hi.\"";
        string caseDirectory = WorkPaths.NewCaseDirectory("calibre-import");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = SourceEpub(caseDirectory);
        var importer = new ScriptedCalibreImporter(new ScriptedCalibreBook(
            text, [new(0, 0, text, "Chapter 1 Start")]));
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, importerFactory: () => importer);

        ImportResult result = workflow.Import(epub);

        Assert.Equal(1, importer.CallCount);
        Assert.Equal(text, File.ReadAllText(Path.Combine(result.Tree.AnalysisDirectory, "calibre", "book.txt")));
        var call = importer.Calls.Single();
        Assert.Equal(epub, call.EpubPath);
        Assert.Equal(result.Tree.AnalysisDirectory, call.WorkDirectory);
        Chapter chapter = Assert.Single(result.Chapters);
        Assert.Equal(0, chapter.SpineIndex);
        Assert.Equal("Chapter 1 Start", chapter.Title);
        Assert.Equal(text, chapter.Text);
    }

    [Fact]
    public void Missing_Calibre_fails_at_import_not_workflow_construction()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("calibre-missing-import");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = SourceEpub(caseDirectory);
        bool resolved = false;
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, importerFactory: () =>
        {
            resolved = true;
            throw new CalibreUnavailableException("bundled Calibre is missing");
        });

        Assert.False(resolved);
        ImportFailedException failure = Assert.Throws<ImportFailedException>(() => workflow.Import(epub));
        Assert.True(resolved);
        Assert.Contains("bundled Calibre is missing", failure.Message);
    }

    [Fact]
    public void Calibre_conversion_failure_becomes_an_import_failure_with_diagnostics()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("calibre-failed-import");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = SourceEpub(caseDirectory);
        var importer = new ScriptedCalibreImporter(new ScriptedCalibreBook(
            "", [], new CalibreImportException("conversion failed", "bounded diagnostic")));
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, importerFactory: () => importer);

        ImportFailedException failure = Assert.Throws<ImportFailedException>(() => workflow.Import(epub));

        Assert.Equal(1, importer.CallCount);
        Assert.Contains("conversion failed", failure.Message);
        Assert.Contains("bounded diagnostic", failure.Message);
    }

    [Fact]
    public void Unexpected_converter_failure_becomes_an_import_failure()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("calibre-unexpected-import");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = SourceEpub(caseDirectory);
        var importer = new ScriptedCalibreImporter(new ScriptedCalibreBook(
            "", [], new InvalidOperationException("converter exploded")));
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, importerFactory: () => importer);

        ImportFailedException failure = Assert.Throws<ImportFailedException>(() => workflow.Import(epub));

        Assert.Contains("converter exploded", failure.Message);
    }

    [Fact]
    public void Converter_cancellation_becomes_an_import_failure()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("calibre-cancelled-import");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = SourceEpub(caseDirectory);
        var importer = new ScriptedCalibreImporter(new ScriptedCalibreBook(
            "", [], new OperationCanceledException("conversion cancelled")));
        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, importerFactory: () => importer);

        ImportFailedException failure = Assert.Throws<ImportFailedException>(() => workflow.Import(epub));

        Assert.Contains("cancelled", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string SourceEpub(string caseDirectory) =>
        EpubBuilder.Book().AddChapter("Text/ch01.xhtml", "Ignored source body.").Build(caseDirectory, "source.epub");
}
