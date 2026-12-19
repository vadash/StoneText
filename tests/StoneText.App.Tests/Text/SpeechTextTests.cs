using StoneText.App.Text;
using Xunit;

namespace StoneText.App.Tests.Text;

/// <summary>
/// The speech form of a chunk: the provider receives the source text without its trailing
/// punctuation, except a final question or exclamation mark. The chunk's seam already supplies the
/// pause, and a local engine otherwise reads a trailing dash, comma, or ellipsis aloud.
/// </summary>
public sealed class SpeechTextTests
{
    [Theory]
    [InlineData("\u201cWe, uh\u2014\u201d", "\u201cWe, uh")]
    [InlineData("\u201cWhat?\u201d", "\u201cWhat?")]
    [InlineData("\u201cStop!\u201d", "\u201cStop!")]
    [InlineData("Hello there.", "Hello there")]
    [InlineData("Wait\u2026", "Wait")]
    [InlineData("One,", "One")]
    [InlineData("A sentence. ", "A sentence")]
    [InlineData("No punctuation", "No punctuation")]
    [InlineData("50%", "50%")]
    [InlineData("Hello!?\u201d", "Hello!?")]
    [InlineData("Trailing (bracket)", "Trailing (bracket")]
    public void ForProvider_strips_trailing_punctuation_but_keeps_a_final_question_or_exclamation(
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
