using StoneText.App.BookProcessing;
using Xunit;

namespace StoneText.App.Tests.BookProcessing;

public sealed class CalibreTextTests
{
    [Fact]
    public void Parse_keeps_the_worked_example_text_heading_and_offsets()
    {
        const string text = "Chapter 1 Start\n\nHello.\n\n\"Hi.\"";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1 Start"]);

        CalibreChapter chapter = Assert.Single(chapters);
        Assert.Equal(0, chapter.SpineIndex);
        Assert.Equal(0, chapter.Start);
        Assert.Equal(text.Length, chapter.Text.Length);
        Assert.Equal("Chapter 1 Start", chapter.Title);
        Assert.Equal(text, chapter.Text);
        Assert.Collection(CalibreText.ParagraphStarts(text),
            start => Assert.Equal(0, start),
            start => Assert.Equal(17, start),
            start => Assert.Equal(25, start));
        Assert.Equal(25, text.IndexOf("\"Hi.\"", StringComparison.Ordinal));
        Assert.Equal(30, text.IndexOf("\"Hi.\"", StringComparison.Ordinal) + "\"Hi.\"".Length);
    }

    [Fact]
    public void Parse_creates_preamble_chapter_zero_and_keeps_chapter_order()
    {
        const string text = "Front matter\n\nChapter 1\nOne.\n\nChapter 2\nTwo.";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1", "Chapter 2"]);

        Assert.Collection(chapters,
            preamble =>
            {
                Assert.Equal(0, preamble.SpineIndex);
                Assert.Equal(0, preamble.Start);
                Assert.Null(preamble.Title);
                Assert.Equal("Front matter\n\n", preamble.Text);
            },
            first =>
            {
                Assert.Equal(1, first.SpineIndex);
                Assert.Equal(14, first.Start);
                Assert.Equal("Chapter 1", first.Title);
                Assert.Equal("Chapter 1\nOne.\n\n", first.Text);
            },
            second =>
            {
                Assert.Equal(2, second.SpineIndex);
                Assert.Equal(30, second.Start);
                Assert.Equal("Chapter 2", second.Title);
                Assert.Equal("Chapter 2\nTwo.", second.Text);
            });
    }

    [Fact]
    public void Parse_matches_repeated_detected_titles_in_order()
    {
        const string text = "Chapter 1\nOne.\nChapter 1\nTwo.";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1", "Chapter 1"]);

        Assert.Collection(chapters,
            first =>
            {
                Assert.Equal(0, first.SpineIndex);
                Assert.Equal(0, first.Start);
                Assert.Equal("Chapter 1\nOne.\n", first.Text);
            },
            second =>
            {
                Assert.Equal(1, second.SpineIndex);
                Assert.Equal(15, second.Start);
                Assert.Equal("Chapter 1\nTwo.", second.Text);
            });
    }

    [Theory]
    [InlineData("Front matter\n\nChapter 1\nBody.")]
    [InlineData("\n \nChapter 1\nBody.")]
    public void Parse_reproduces_the_exact_input_when_chapter_text_is_joined(string text)
    {
        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1"]);

        Assert.Equal(text, string.Concat(chapters.Select(chapter => chapter.Text)));
    }

    [Fact]
    public void Parse_prepends_whitespace_only_preamble_to_the_first_detected_chapter()
    {
        const string text = "\n \nChapter 1\nBody.";

        CalibreChapter chapter = Assert.Single(CalibreText.Parse(text, ["Chapter 1"]));

        Assert.Equal(0, chapter.Start);
        Assert.Equal("Chapter 1", chapter.Title);
        Assert.Equal(text, chapter.Text);
    }

    [Fact]
    public void Parse_preserves_utf16_offsets_after_unicode_text()
    {
        const string text = "序章\n\n😀 said.\n\nChapter Two\nBye.";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["序章", "Chapter Two"]);

        int secondStart = text.IndexOf("Chapter Two", StringComparison.Ordinal);
        Assert.Equal(2, chapters.Count);
        Assert.Equal(0, chapters[0].Start);
        Assert.Equal(text[..secondStart], chapters[0].Text);
        Assert.Equal(secondStart, chapters[1].Start);
        Assert.Equal(text[secondStart..], chapters[1].Text);
    }

    [Fact]
    public void Parse_splits_only_identical_standalone_lines()
    {
        const string text = "Chapter 1\nA Chapter 1 mention.\n\nChapter 10\nBody.";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1", "Chapter 10"]);

        Assert.Equal(2, chapters.Count);
        Assert.Equal("Chapter 1", chapters[0].Title);
        Assert.Equal("Chapter 10", chapters[1].Title);
    }

    [Fact]
    public void Parse_skips_a_whitespace_only_chapter_between_readable_chapters()
    {
        const string text = "Chapter 1\nOne.\n\nChapter 2\n\n\nChapter 3\nThree.";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1", "Chapter 2", "Chapter 3"]);

        Assert.Collection(chapters,
            first => Assert.Equal("Chapter 1", first.Title),
            third => Assert.Equal("Chapter 3", third.Title));
        Assert.Equal([0, 1], chapters.Select(chapter => chapter.SpineIndex).ToArray());
    }

    [Fact]
    public void Parse_skips_an_ornament_only_chapter_without_letters_or_digits()
    {
        const string text = "Chapter 1\nOne.\n\nPlates\n***\n\nChapter 3\nThree.";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1", "Plates", "Chapter 3"]);

        Assert.Equal(["Chapter 1", "Chapter 3"], chapters.Select(chapter => chapter.Title!).ToArray());
    }

    [Fact]
    public void Parse_skips_an_ornament_only_preamble()
    {
        const string text = "***\n\nChapter 1\nBody.\n\nChapter 2\nTwo.";

        IReadOnlyList<CalibreChapter> chapters = CalibreText.Parse(text, ["Chapter 1", "Chapter 2"]);

        Assert.Collection(chapters,
            first =>
            {
                Assert.Equal(0, first.Start);
                Assert.Equal("Chapter 1", first.Title);
                Assert.Equal("***\n\nChapter 1\nBody.\n\n", first.Text);
            },
            second =>
            {
                Assert.Equal(22, second.Start);
                Assert.Equal("Chapter 2", second.Title);
                Assert.Equal("Chapter 2\nTwo.", second.Text);
            });
    }

    [Fact]
    public void Parse_rejects_when_every_chapter_is_empty()
    {
        Assert.Throws<CalibreTextException>(() => CalibreText.Parse("Chapter 1\n\nChapter 2\n", ["Chapter 1", "Chapter 2"]));
    }

    [Fact]
    public void Parse_rejects_a_chapter_with_no_text_after_its_heading()
    {
        Assert.Throws<CalibreTextException>(() => CalibreText.Parse("Chapter 1\n", ["Chapter 1"]));
    }

    [Fact]
    public void Parse_rejects_zero_detected_chapters()
    {
        Assert.Throws<CalibreTextException>(() => CalibreText.Parse("Body text.", []));
    }

    [Fact]
    public void Parse_rejects_a_missing_detected_title()
    {
        Assert.Throws<CalibreTextException>(() => CalibreText.Parse("Chapter 1\nBody.", ["Chapter 2"]));
    }

    [Fact]
    public void Parse_rejects_a_missing_repeated_title_occurrence()
    {
        Assert.Throws<CalibreTextException>(() =>
            CalibreText.Parse("Chapter 1\nBody.", ["Chapter 1", "Chapter 1"]));
    }

    [Fact]
    public void Parse_rejects_an_extra_unmatched_title_occurrence()
    {
        Assert.Throws<CalibreTextException>(() =>
            CalibreText.Parse("Chapter 1\nOne.\nChapter 1\nTwo.\nChapter 1\nThree.", ["Chapter 1", "Chapter 1"]));
    }

    [Fact]
    public void Parse_rejects_out_of_order_title_occurrences()
    {
        Assert.Throws<CalibreTextException>(() =>
            CalibreText.Parse("Chapter 1\nOne.\nChapter 1\nAgain.\nChapter 2\nTwo.", ["Chapter 1", "Chapter 2", "Chapter 1"]));
    }

    [Theory]
    [InlineData("Chapter 1\r\nBody.")]
    [InlineData("\uFEFFChapter 1\nBody.")]
    public void Parse_rejects_non_canonical_text(string text)
    {
        Assert.Throws<CalibreTextException>(() => CalibreText.Parse(text, ["Chapter 1"]));
    }
}
