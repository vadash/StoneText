using StoneText.App.Text;
using Xunit;

namespace StoneText.App.Tests.Text;

/// <summary>
/// The deterministic English TTS normalizer: context-aware Roman numerals, common titles and
/// abbreviations, URL host extraction, stat and symbol shorthands, and shouting all-caps words
/// without damaging known acronyms or consonant-only abbreviations.
/// </summary>
public sealed class SpeechNormalizerTests
{
    [Theory]
    [InlineData("Chapter IV", "Chapter 4")]
    [InlineData("Part IX: Return", "Part 9: Return")]
    [InlineData("Book XII", "Book 12")]
    [InlineData("Henry VIII ruled", "Henry 8 ruled")]
    [InlineData("King Louis XIV", "King Louis 14")]
    [InlineData("World War II", "World War 2")]
    [InlineData("I think I know", "I think I know")]
    [InlineData("the book I read", "the book I read")]
    [InlineData("the part I played", "the part I played")]
    [InlineData("the act I saw", "the act I saw")]
    [InlineData("Chapter I", "Chapter 1")]
    [InlineData("Book I", "Book 1")]
    public void Roman_numerals_convert_only_in_a_context_that_names_them(string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("Mr. Smith and Mrs. Jones", "Mister Smith and Missus Jones")]
    [InlineData("Ms. Lee visited Dr. Ray", "Mizz Lee visited Doctor Ray")]
    [InlineData(
        "Prof. Adams, Sgt. Cole, Capt. Pike, Lt. Cross, Col. Reyes, Gen. Grant",
        "Professor Adams, Sergeant Cole, Captain Pike, Lieutenant Cross, Colonel Reyes, General Grant")]
    [InlineData("cats vs. dogs, etc.", "cats versus dogs, et cetera")]
    [InlineData("e.g. this, i.e. that", "for example this, that is that")]
    public void Common_titles_and_abbreviations_expand(string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("Visit https://example.com/path now", "Visit example.com now")]
    [InlineData("Read http://example.org/a?b=c.", "Read example.org.")]
    public void Urls_reduce_to_their_host(string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("Strength: +15%", "Strength: plus 15 percent")]
    [InlineData("-10%", "minus 10 percent")]
    [InlineData("15%", "15 percent")]
    [InlineData("HP: 12/20", "HP: 12 of 20")]
    [InlineData("12/20 MP", "12 of 20 MP")]
    [InlineData("STR: 12/20", "STR: 12 of 20")]
    [InlineData("Mix 1/2 cup", "Mix 1/2 cup")]
    [InlineData("rock & roll", "rock and roll")]
    [InlineData("A&B", "A&B")]
    public void Stat_and_symbol_shorthands_expand(string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("STOP RIGHT THERE!", "Stop right there!")]
    [InlineData("STOP. RIGHT!", "Stop. Right!")]
    [InlineData("FBI AND NASA AND RPG AND HP", "FBI AND NASA AND RPG AND HP")]
    [InlineData("HTML PDF NPC", "HTML PDF NPC")]
    public void Shouting_all_caps_words_title_to_sentence_case_without_breaking_acronyms(
        string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }
}
