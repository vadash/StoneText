using StoneText.App.BookProcessing;
using Xunit;

namespace StoneText.App.Tests.BookProcessing;

public sealed class ChapterInclusionTests
{
    [Theory]
    [InlineData("Information")]
    [InlineData("INFORMATION")]
    [InlineData("Synopsis")]
    [InlineData("Synopsis:")]
    [InlineData("Author's Note")]
    [InlineData("Author\u2019s Note")]
    [InlineData("Author Note")]
    [InlineData("Authors' Note")]
    [InlineData("Translator's Note")]
    [InlineData("Translator Note")]
    [InlineData("Cover")]
    [InlineData("Cover Page")]
    public void DefaultIncluded_excludes_webnovel_front_matter_titles(string title)
    {
        Assert.False(Chapter.DefaultIncluded(title, "Some body text here for the chapter.", true, null));
    }

    [Theory]
    [InlineData("Chapter 1: Information Broker")]
    [InlineData("Chapter 12: Synopsis")]
    [InlineData("Chapter 1")]
    [InlineData("Authoritative Guide")]
    [InlineData("Covering the Basics")]
    public void DefaultIncluded_keeps_story_chapters_with_similar_titles(string title)
    {
        Assert.True(Chapter.DefaultIncluded(title, "He opened the door and stepped inside.", true, null));
    }

    [Fact]
    public void DefaultIncluded_excludes_the_webtoepub_signature_without_a_title()
    {
        string text = "Information\n\nTable of Contents URL: https://www.scribblehub.com/series/1/foo/\n\nPlease enjoy the story and thanks for reading all of this introductory material here.";

        Assert.False(Chapter.DefaultIncluded(null, text, true, null));
    }

    [Fact]
    public void DefaultIncluded_excludes_the_webtoepub_signature_under_a_story_title()
    {
        string text = "Table of Contents URL: http://example.com/series\n\nMany words follow here in this opening block to exceed ten words easily yes indeed.";

        Assert.False(Chapter.DefaultIncluded("Chapter 1", text, true, null));
    }

    [Fact]
    public void DefaultIncluded_keeps_a_later_table_of_contents_url_mention_in_the_story()
    {
        string opening = string.Join("\n\n", Enumerable.Repeat("He walked through the market and looked at every stall carefully.", 10));
        string text = opening + "\n\nTable of Contents URL: https://example.com\n\nThe story continues from there without pause.";

        Assert.True(Chapter.DefaultIncluded("Chapter 1", text, true, null));
    }
}
