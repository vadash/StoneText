using StoneText.App.Text;
using Xunit;

namespace StoneText.App.Tests.Text;

/// <summary>
/// The speech form of a chunk: invisible artifacts are removed, typographic runs are normalized,
/// enclosing delimiters are stripped symmetrically, and only dangling trailing commas, colons,
/// dashes, and ellipses are trimmed. Terminal periods, question marks, and exclamation marks stay
/// because providers use them for cadence, and interior line breaks join with a pause-appropriate
/// separator so no provider receives a raw newline.
/// </summary>
public sealed class SpeechTextTests
{
    [Theory]
    [InlineData("\u201cWe, uh\u2014\u201d", "We, uh")]
    [InlineData("\u201cWhat?\u201d", "What?")]
    [InlineData("\u201cStop!\u201d", "Stop!")]
    [InlineData("\"Quoted.\"", "Quoted.")]
    [InlineData("\u2018Single\u2019", "Single")]
    [InlineData("\u2018Don\u2019t\u2019", "Don't")]
    [InlineData("*Italic*", "Italic")]
    [InlineData("[Alert: Level Up!]", "Alert: Level Up!")]
    [InlineData("(bracket)", "bracket")]
    [InlineData("Trailing (bracket)", "Trailing (bracket)")]
    [InlineData("Hello there.", "Hello there.")]
    [InlineData("Wait\u2026", "Wait")]
    [InlineData("One,", "One")]
    [InlineData("A sentence. ", "A sentence.")]
    [InlineData("No punctuation", "No punctuation")]
    [InlineData("50%", "50 percent")]
    [InlineData("Hello!?\u201d", "Hello!?")]
    public void ForProvider_cleans_delimiters_and_trailing_punctuation_symmetrically(
        string text, string expected)
    {
        Assert.Equal(expected, SpeechText.ForProvider(text));
    }

    [Fact]
    public void ForProvider_keeps_the_text_when_nothing_trails_it()
    {
        const string text = "The room answered";

        Assert.Equal(text, SpeechText.ForProvider(text));
    }

    [Fact]
    public void ForProvider_removes_invisible_and_zero_width_artifacts()
    {
        const string text = "Ti\u00ADan\u200B \uFEFFZihao";

        Assert.Equal("Tian Zihao", SpeechText.ForProvider(text));
    }

    [Theory]
    [InlineData("Wait---what", "Wait, what")]
    [InlineData("Wait\u2014\u2014what", "Wait, what")]
    [InlineData("Well... maybe", "Well\u2026 maybe")]
    [InlineData("don\u2019t stop", "don't stop")]
    [InlineData("\u201cIt\u2019s fine,\u201d she said.", "\"It's fine,\" she said.")]
    public void ForProvider_normalizes_interior_typographic_runs(string text, string expected)
    {
        Assert.Equal(expected, SpeechText.ForProvider(text));
    }

    [Fact]
    public void ForProvider_normalizes_a_trailing_abbreviation_instead_of_chopping_its_period()
    {
        Assert.Equal("Doctor", SpeechText.ForProvider("Dr."));
    }

    [Theory]
    [InlineData("Strength: 14\nAgility: 12", "Strength: 14. Agility: 12")]
    [InlineData("Hello.\nWorld", "Hello. World")]
    [InlineData("Hello!\r\nWorld", "Hello! World")]
    [InlineData("Hello?\n\nWorld", "Hello? World")]
    [InlineData("Wait…\nWorld", "Wait… World")]
    [InlineData("One,\nTwo", "One, Two")]
    [InlineData("One:\nTwo", "One: Two")]
    [InlineData("One;\nTwo", "One; Two")]
    [InlineData("One—\nTwo", "One— Two")]
    [InlineData("One–\nTwo", "One– Two")]
    [InlineData("Strength: 14 \n  Agility: 12", "Strength: 14. Agility: 12")]
    [InlineData("He said \"Stop!\"\nNext", "He said \"Stop!\" Next")]
    [InlineData("\nLeading", "Leading")]
    public void ForProvider_replaces_line_breaks_with_a_pause_appropriate_separator(string text, string expected)
    {
        string result = SpeechText.ForProvider(text);

        Assert.Equal(expected, result);
        Assert.DoesNotContain('\n', result);
        Assert.DoesNotContain('\r', result);
    }
}
