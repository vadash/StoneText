using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>Reading canonical Calibre TXT: chapter order, exact text, titles, and inclusion.</summary>
public sealed partial class BookWorkflowImportTests
{
    [Fact]
    public void Import_reads_chapters_in_Calibre_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("calibre-order");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/source.xhtml", "Source body").Build(caseDirectory, "book.epub");
        const string first = "Chapter 4\nDelta.";
        const string second = "Chapter 2\nBeta.";
        var importer = new ScriptedCalibreImporter(new ScriptedCalibreBook(
            first + "\n\n" + second,
            [new(0, 0, first, "Chapter 4"), new(1, first.Length + 2, second, "Chapter 2")]));

        ImportResult result = BookWorkflowFixture.Open(dataRoot, importerFactory: () => importer).Import(epub);

        Assert.Collection(result.Chapters,
            firstChapter =>
            {
                Assert.Equal(0, firstChapter.SpineIndex);
                Assert.Equal(1, firstChapter.SpinePosition);
                Assert.Equal("Chapter 4", firstChapter.Title);
                Assert.Equal(first, firstChapter.Text);
            },
            secondChapter =>
            {
                Assert.Equal(1, secondChapter.SpineIndex);
                Assert.Equal(2, secondChapter.SpinePosition);
                Assert.Equal("Chapter 2", secondChapter.Title);
                Assert.Equal(second, secondChapter.Text);
            });
    }

    [Fact]
    public void Included_chapter_text_preserves_exact_Calibre_TXT()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("calibre-exact-text");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/source.xhtml", "Source body").Build(caseDirectory, "book.epub");
        const string preamble = "Front matter\n\n";
        const string first = "Chapter 1\nLine one.  Double space.\n\n\"Hi.\"";
        const string second = "Chapter 2\nSecond chapter body";
        var importer = new ScriptedCalibreImporter(new ScriptedCalibreBook(
            preamble + first + "\n\n" + second,
            [
                new(0, 0, preamble, null),
                new(1, preamble.Length, first, "Chapter 1"),
                new(2, preamble.Length + first.Length + 2, second, "Chapter 2"),
            ]));

        ImportResult result = BookWorkflowFixture.Open(dataRoot, importerFactory: () => importer).Import(epub);

        Assert.Equal(new[] { preamble, first, second }, result.Chapters.Select(chapter => chapter.Text));
        Assert.Equal(new[] { null, "Chapter 1", "Chapter 2" }, result.Chapters.Select(chapter => chapter.Title));
        Assert.Equal(result.Chapters.Select(chapter => chapter.Text), result.IncludedChapters.Select(chapter => chapter.Text));
    }

    [Fact]
    public async Task Import_publishes_every_chapter_as_one_row_in_Calibre_order()
    {
        (_, MainWindowViewModel twelveRows, _) = await ImportAsync(12, "rows-twelve");
        Assert.Equal(12, twelveRows.Rows.Count);
        Assert.Equal(
            [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12],
            twelveRows.Rows.Select(row => row.SpinePosition).ToArray());
        Assert.Equal("1: Chapter 1", twelveRows.Rows[0].Label);
        Assert.Equal("12: Chapter 12", twelveRows.Rows[11].Label);

        (_, MainWindowViewModel oneRow, _) = await ImportAsync(1, "rows-one");
        Assert.Single(oneRow.Rows);
    }

    [Fact]
    public async Task Checkbox_toggles_drive_included_Calibre_chapter_text()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) = await ImportAsync(12, "toggle");

        Assert.True(model.CanEditInclusion);
        model.Rows[1].Included = false;
        IReadOnlyList<Chapter> included = workflow.ReadSnapshot().Import!.IncludedChapters;
        Assert.Equal(11, included.Count);
        Assert.DoesNotContain(included, chapter => chapter.Title == "Chapter 2");
        Assert.Equal(
            ["Chapter 1", "Chapter 3", "Chapter 4"],
            included.Take(3).Select(chapter => chapter.Title));
        Assert.DoesNotContain("Body 2.", string.Concat(included.Select(chapter => chapter.Text)), StringComparison.Ordinal);

        model.Rows[1].Included = true;
        Assert.Equal(12, workflow.ReadSnapshot().Import!.IncludedChapters.Count);
    }

    [Fact]
    public async Task A_row_from_a_replaced_book_cannot_move_the_new_books_chapter()
    {
        (BookWorkflow workflow, MainWindowViewModel model, ImportResult first) = await ImportAsync(2, "stale-row-reimport");
        ChapterRowViewModel stale = model.Rows[0];

        await model.ImportAsync();
        await model.ReplaceAsync();

        ChapterRowViewModel current = model.Rows[0];
        Assert.NotEqual(first.ConversionId, workflow.ReadSnapshot().Import!.ConversionId);
        Assert.True(current.Included);

        current.Included = false;
        Assert.False(current.Included);

        stale.Included = true;

        Assert.False(stale.Included);
        Assert.False(current.Included);
        Assert.False(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1).Included);
    }

    [Fact]
    public void A_preamble_row_uses_the_ordinal_fallback_label()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preamble-row");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/source.xhtml", "Source body").Build(caseDirectory, "book.epub");
        const string text = "Front matter\n\nChapter 1\nBody.";
        var importer = new ScriptedCalibreImporter(new ScriptedCalibreBook(
            text,
            [new(0, 0, "Front matter\n\n", null), new(1, 13, "Chapter 1\nBody.", "Chapter 1")]));

        BookWorkflow workflow = BookWorkflowFixture.Open(dataRoot, importerFactory: () => importer);
        ImportResult result = workflow.Import(epub);

        ChapterInclusion preamble = workflow.ReadSnapshot().Chapters.Single(row => row.SpinePosition == 1);
        Assert.Null(preamble.Title);
        var row = new ChapterRowViewModel(preamble, workflow);
        Assert.Equal("1: Chapter 1", row.Label);
    }
}
