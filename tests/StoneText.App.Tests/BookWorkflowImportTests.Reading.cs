using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Reading the source book: spine order, exact body text, and empty chapters that stay
/// included.
/// </summary>
public sealed partial class BookWorkflowImportTests
{
    [Fact]
    public void Import_reads_chapters_in_exact_spine_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("spine-order");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/aaa_first_filename.xhtml", "Doc alpha body")
            .AddChapter("Text/bbb_second_filename.xhtml", "Doc beta body")
            .AddChapter("Text/ccc_third_filename.xhtml", "Doc gamma body")
            .AddChapter("Text/ddd_fourth_filename.xhtml", "Doc delta body")
            .SetSpineOrder(
                "Text/ddd_fourth_filename.xhtml",
                "Text/ccc_third_filename.xhtml",
                "Text/bbb_second_filename.xhtml",
                "Text/aaa_first_filename.xhtml")
            .SetTocOrder(
                "Text/bbb_second_filename.xhtml",
                "Text/ddd_fourth_filename.xhtml",
                "Text/aaa_first_filename.xhtml",
                "Text/ccc_third_filename.xhtml")
            .Build(caseDirectory, "book.epub");

        var workflow = BookWorkflowFixture.Open(dataRoot);
        ImportResult result = workflow.Import(epub);

        Assert.Equal(
            [
                "Text/ddd_fourth_filename.xhtml",
                "Text/ccc_third_filename.xhtml",
                "Text/bbb_second_filename.xhtml",
                "Text/aaa_first_filename.xhtml",
            ],
            result.Chapters.Select(chapter => chapter.SourceHref).ToArray());
        Assert.Equal([1, 2, 3, 4], result.Chapters.Select(chapter => chapter.SpinePosition).ToArray());
        Assert.Contains("Doc alpha body", result.Chapters[3].Text, StringComparison.Ordinal);
        Assert.Contains("Doc delta body", result.Chapters[0].Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Extraction decision (spec §4 "speech text … excluding EPUB markup", no silent removal):
    /// chapter text is the spine document's body content. Head/title and script/style subtrees
    /// are document metadata or code, not speech, and are excluded; body content — headings and
    /// inline footnotes included — is kept, and text nodes concatenate exactly as they appear:
    /// no invented separators or whitespace, so adjacent blocks fuse only where the source does.
    /// </summary>
    [Fact]
    public void Included_chapter_text_preserves_exact_body_text_in_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("exact-text");
        string dataRoot = CreateDataRoot(caseDirectory);
        string rawDocument =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Front title text</title><style>p { color: red }</style><script>headCode();</script></head><body>
            <p>Line one.  Double space.</p><p>&amp; entity &lt;kept&gt;<sup><a href="#note-1">1</a></sup></p>
            <div><p>Nested text</p>trailing text node<script>bodyCode();</script><style>div { }</style></div><!-- a comment that must not appear -->
            </body></html>
            """;
        string epub = EpubBuilder.Book()
            .AddRawDocument("Text/front.xhtml", rawDocument)
            .AddChapter("Text/second.xhtml", "Second chapter body")
            .SetSpineOrder("Text/front.xhtml", "Text/second.xhtml")
            .Build(caseDirectory, "exact.epub");

        var workflow = BookWorkflowFixture.Open(dataRoot);
        workflow.Import(epub);

        IReadOnlyList<Chapter> included = workflow.ReadSnapshot().Import!.IncludedChapters;
        Assert.Equal(2, included.Count);
        // Body text nodes are concatenated exactly as they appear: the inter-element newlines
        // stay, no separator is invented between adjacent blocks, the entity keeps its decoded
        // text, and the inline footnote marker fuses with the paragraph. No normalization.
        Assert.StartsWith("\nLine one.", included[0].Text, StringComparison.Ordinal);
        Assert.Contains("Double space.& entity <kept>1\n", included[0].Text, StringComparison.Ordinal);
        Assert.Contains("Nested texttrailing text node\n", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Front title text", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("color: red", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("headCode", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("bodyCode", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("a comment that must not appear", included[0].Text, StringComparison.Ordinal);
        // Body headings are body content and stay, joined to the body with no invented separator.
        Assert.Contains("Ignored HeadingSecond chapter body", included[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_records_paragraph_breaks_between_blocks_and_after_line_break_runs()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("paragraph-breaks");
        string dataRoot = CreateDataRoot(caseDirectory);
        const string rawDocument =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>T</title></head><body><p>Alpha.</p><p>Beta.</p><div>Gamma.</div>Delta.<br/>Epsilon.<br/><br/>Zeta.</body></html>
            """;
        string epub = EpubBuilder.Book()
            .AddRawDocument("Text/breaks.xhtml", rawDocument)
            .SetSpineOrder("Text/breaks.xhtml")
            .Build(caseDirectory, "breaks.epub");

        ImportResult result = BookWorkflowFixture.Open(dataRoot).Import(epub);

        Chapter chapter = Assert.Single(result.Chapters);
        // Text stays exact: breaks are offsets beside it, never invented separators.
        Assert.Equal("Alpha.Beta.Gamma.Delta.Epsilon.Zeta.", chapter.Text);
        // A break after each contributing block and after the two-line-break run; the single br
        // between Delta. and Epsilon. is a line break, not a paragraph.
        Assert.Equal([6, 11, 17, 31], chapter.ParagraphBreaks.ToArray());
    }

    [Fact]
    public void Empty_chapter_body_stays_an_included_chapter_with_empty_text()
    {
        // An empty body is a real spine document, not a reason to renumber or drop rows: the
        // chapter keeps its position, stays included, and carries the exact empty body text.
        string caseDirectory = WorkPaths.NewCaseDirectory("empty-chapter");
        string dataRoot = CreateDataRoot(caseDirectory);
        string emptyDocument =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Empty</title></head><body></body></html>
            """;
        string epub = EpubBuilder.Book()
            .AddChapter("Text/normal.xhtml", "Normal body")
            .AddRawDocument("Text/empty.xhtml", emptyDocument)
            .SetSpineOrder("Text/normal.xhtml", "Text/empty.xhtml")
            .Build(caseDirectory, "empty-chapter.epub");

        var workflow = BookWorkflowFixture.Open(dataRoot);
        ImportResult result = workflow.Import(epub);

        Assert.Equal(["Text/normal.xhtml", "Text/empty.xhtml"], result.Chapters.Select(chapter => chapter.SourceHref).ToArray());
        Chapter empty = result.Chapters[1];
        Assert.Equal(2, empty.SpinePosition);
        Assert.Equal(string.Empty, empty.Text);
        Assert.True(empty.Included);
        Assert.Equal(
            ["Text/normal.xhtml", "Text/empty.xhtml"],
            workflow.ReadSnapshot().Import!.IncludedChapters.Select(chapter => chapter.SourceHref).ToArray());
    }

    [Fact]
    public async Task Edge_view_beyond_ten_rows_shows_first_and_last_five()
    {
        (BookWorkflow workflow, MainWindowViewModel model, ImportResult _) = await ImportAsync(12, "edge-twelve");

        Assert.Equal(10, model.Rows.Count);
        Assert.Equal(
            [1, 2, 3, 4, 5, 8, 9, 10, 11, 12],
            model.Rows.Select(row => row.SpinePosition).ToArray());
        Assert.Equal(12, workflow.ReadSnapshot().Import!.Chapters.Count);
    }

    [Fact]
    public async Task Edge_view_up_to_ten_rows_shows_every_row_once()
    {
        (_, MainWindowViewModel tenRows, _) = await ImportAsync(10, "edge-ten");
        Assert.Equal(10, tenRows.Rows.Count);
        Assert.Equal(10, tenRows.Rows.Select(row => row.SpinePosition).Distinct().Count());

        (_, MainWindowViewModel oneRow, _) = await ImportAsync(1, "edge-one");
        Assert.Single(oneRow.Rows);

        (_, MainWindowViewModel elevenRows, _) = await ImportAsync(11, "edge-eleven");
        Assert.Equal(10, elevenRows.Rows.Count);
        Assert.Equal([1, 2, 3, 4, 5, 7, 8, 9, 10, 11], elevenRows.Rows.Select(row => row.SpinePosition).ToArray());
    }

    [Fact]
    public async Task Checkbox_toggles_drive_included_chapter_text()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) = await ImportAsync(12, "toggle");

        Assert.True(model.CanEditInclusion);
        model.Rows[1].Included = false;
        IReadOnlyList<Chapter> included = workflow.ReadSnapshot().Import!.IncludedChapters;
        Assert.Equal(11, included.Count);
        Assert.DoesNotContain(included, chapter => chapter.SourceHref == "Text/ch11.xhtml");
        Assert.Equal(
            ["Text/ch12.xhtml", "Text/ch10.xhtml", "Text/ch09.xhtml"],
            included.Take(3).Select(chapter => chapter.SourceHref).ToArray());

        Assert.DoesNotContain("Chapter 11 body", string.Concat(included.Select(chapter => chapter.Text)), StringComparison.Ordinal);

        model.Rows[1].Included = true;
        Assert.Equal(12, workflow.ReadSnapshot().Import!.IncludedChapters.Count);
    }

    [Fact]
    public async Task A_row_from_a_replaced_book_cannot_move_the_new_books_chapter()
    {
        (BookWorkflow workflow, MainWindowViewModel model, ImportResult first) = await ImportAsync(2, "stale-row-reimport");
        ChapterRowViewModel stale = model.Rows[0];

        await model.ImportAsync();

        ChapterRowViewModel current = model.Rows[0];
        Assert.NotSame(stale, current);
        Assert.NotEqual(first.ConversionId, workflow.ReadSnapshot().Import!.ConversionId);
        Assert.True(current.Included);

        // Exclude the new book's chapter first, so a stale write that matches on position alone
        // must change an observable value instead of asking for the value already held.
        current.Included = false;
        Assert.False(current.Included);

        stale.Included = true;

        Assert.False(stale.Included);
        Assert.False(current.Included);
        Assert.False(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1).Included);
    }
}
