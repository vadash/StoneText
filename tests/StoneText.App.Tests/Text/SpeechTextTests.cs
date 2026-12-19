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

    [Theory]
    [InlineData("He thought, * no way * today.", "He thought, no way today.")]
    [InlineData(
        "*I've finally unlocked an active skill! *rejoiced Han Xiao.",
        "I've finally unlocked an active skill! rejoiced Han Xiao.")]
    [InlineData("Visit https://example.com/path now", "Visit now")]
    [InlineData("Read http://example.org/a?b=c.", "Read.")]
    [InlineData("Kiymetl + Enochhttps://i.ibb.co/HP35QZv/Kiymetl.png", "Kiymetl Enoch")]
    [InlineData("Discord: https://discord.gg/t2gPEt3", "")]
    [InlineData("Discord: https://discord.gg/abc.", "")]
    [InlineData("[****] is gone.", "redacted is gone.")]
    [InlineData("(****) is gone.", "(redacted) is gone.")]
    [InlineData("No!!!", "No!!!")]
    [InlineData("Really???", "Really???")]
    [InlineData("Lv. 1 \u2192 Lv. 2 \u2192 Lv. 3", "Level 1, Level 2, Level 3")]
    [InlineData("1.5 \u2192 2.5 \u2192 3.5", "1.5, 2.5, 3.5")]
    [InlineData("https://discord.gg/t2gPEt3", "")]
    [InlineData("Oh sh*t! F*** this b*tch, you as*hole!", "Oh shit! Fuck this bitch, you asshole!")]
    [InlineData("Today is the day to carry out the \u2588\u2588\u2588 Plan.", "Today is the day to carry out the redacted Plan.")]
    [InlineData("[Race: *****]", "Race: redacted")]
    [InlineData("\U0001F534 REC SEP 13, 2018 [\u25AE\u25AE\u25AF\u25AF\u25AF 40%]", "REC SEP 13, 2018 40 percent")]
    [InlineData("Fruit of Face <sup>1</sup> ?", "Fruit of Face?")]
    [InlineData("Snatch \u2192 Analyze \u2192 Build", "Snatch, Analyze, Build")]
    [InlineData("Lv. 1 -> Lv. 2", "Level 1 to Level 2")]
    [InlineData("Energy Rank: 1~2", "Energy Rank: 1 to 2")]
    [InlineData("[Sonic Bomb] * 24", "Sonic Bomb times 24")]
    [InlineData("[Concentration] gave him a 10% increase.", "Concentration gave him a 10 percent increase.")]
    [InlineData("<<Tom's Introduction to Machinery>>", "Tom's Introduction to Machinery")]
    [InlineData("|| You have succeeded. ||", "You have succeeded.")]
    [InlineData("He wasn`t sure.", "He wasn't sure.")]
    [InlineData("1 Endurance = 15 Max HP", "1 Endurance equals 15 Max HP")]
    [InlineData("+1 Endurance", "plus 1 Endurance")]
    [InlineData("an arc of 150\u00B0 and 20m.", "an arc of 150 degrees and 20m.")]
    [InlineData("****does this look good?*****", "does this look good?")]
    [InlineData("*husband**!*", "husband!")]
    [InlineData("=== Title ===", "Title")]
    [InlineData("1081 Milestone _____", "1081 Milestone")]
    [InlineData("foo_bar", "foo bar")]
    [InlineData("__bold__", "bold")]
    [InlineData("**bold** word", "bold word")]
    [InlineData("@Luzman waved", "Luzman waved")]
    [InlineData("\u266A music \u266A", "music")]
    [InlineData("<Species: Human>", "Species: Human")]
    [InlineData("<<Book Title>>", "Book Title")]
    [InlineData("\u300CHello\u300D", "Hello")]
    [InlineData("\u3010Alert\u3011", "Alert")]
    [InlineData("{rage}", "rage")]
    [InlineData("one || two", "one, two")]
    [InlineData("wife \u25BA", "wife")]
    [InlineData("<- click there", "click there")]
    [InlineData("Mail bob@example.com today.", "Mail today.")]
    [InlineData("(https://example.com/path)", "")]
    public void ForProvider_cleans_worked_examples(string text, string expected)
    {
        Assert.Equal(expected, SpeechText.ForProvider(text));
    }

    [Theory]
    [InlineData("a\u200Bb\u2060c\U00100000d\u0001e", "abcde")]
    [InlineData("A\u00A0B\u2011C\u3000D", "A B-C D")]
    [InlineData("Fish &amp; chips &mdash; tasty", "Fish and chips \u2014 tasty")]
    [InlineData("Don&#8217;t", "Don't")]
    [InlineData("90&#176;", "90 degrees")]
    [InlineData("A&#x2014;B", "A\u2014B")]
    [InlineData("Fish &AMP; chips", "Fish and chips")]
    [InlineData("A&NBSP;B", "A B")]
    [InlineData("A&#0;B&#xD800;C", "ABC")]
    [InlineData("A&#8203;B", "AB")]
    [InlineData("A&#xE000;B", "AB")]
    [InlineData("A&#160;B", "A B")]
    [InlineData("A&#8209;B", "A-B")]
    [InlineData("T\u00ADian Z\u200Bihao", "Tian Zihao")]
    public void ForProvider_strips_invisible_and_entity_artifacts(string text, string expected)
    {
        Assert.Equal(expected, SpeechText.ForProvider(text));
    }

    [Theory]
    [InlineData("***\nInspection failed.\n***", "Inspection failed.")]
    [InlineData("One.\n***\nTwo.", "One. Two.")]
    [InlineData("Hello.\nDiscord: https://discord.gg/abc123\nWorld.", "Hello. World.")]
    [InlineData("Hello.\nhttps://example.com/foo\nWorld.", "Hello. World.")]
    [InlineData("Hello.\nPatreon: https://patreon.com/foo\nWorld.", "Hello. World.")]
    public void ForProvider_drops_standalone_non_speech_and_link_label_lines(string text, string expected)
    {
        Assert.Equal(expected, SpeechText.ForProvider(text));
    }

    [Fact]
    public void ForProvider_dezalgos_overlay_text_but_keeps_single_diacritics()
    {
        Assert.Equal(
            "He barked \"Gervul\"",
            SpeechText.ForProvider("He barked \"G\u0335\u030Ee\u0337\u0301\u0320r\u0338\u0304\u0333v\u0338\u030C\u031Du\u0338\u030A\u0333l\""));
        Assert.Equal("Riders of Th\u00E9oden!", SpeechText.ForProvider("Riders of Th\u00E9oden!"));
        Assert.Equal("Uh-oh-uh", SpeechText.ForProvider("Uh\u0489\u0489-oh\u0489\u0488-uh\u0489"));
    }

    [Fact]
    public void ForProvider_removes_symbol_smash_without_touching_the_sentence()
    {
        string result = SpeechText.ForProvider(
            "Jupiter cried, \"I fu*k !^&#@&*@&\u2026 just you wait!\"");

        Assert.Equal("Jupiter cried, \"I fuck\u2026 just you wait!\"", result);
        Assert.DoesNotContain("!^&", result);
    }
}
