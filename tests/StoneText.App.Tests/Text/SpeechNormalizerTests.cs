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
    [InlineData("Visit https://example.com/path now", "Visit now")]
    [InlineData("Read http://example.org/a?b=c.", "Read.")]
    [InlineData("Enochhttps://i.ibb.co/foo.png", "Enoch")]
    [InlineData("Visit www.example.com/path now", "Visit now")]
    [InlineData("Visit example.com/path now", "Visit now")]
    [InlineData("Join discord.gg/t2gPEt3 now", "Join now")]
    [InlineData("Join dsc.gg/abc now", "Join now")]
    [InlineData("Visit patreon.com now", "Visit now")]
    [InlineData("Visit royalroad.com now", "Visit now")]
    [InlineData("Mail bob@example.com now", "Mail now")]
    [InlineData("Mail bob@example.com.", "Mail.")]
    [InlineData("(https://example.com/path)", "")]
    [InlineData("See https:// now", "See now")]
    [InlineData("Visit https://example.com/path, now", "Visit, now")]
    public void Urls_and_emails_are_removed(string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("Oh sh*t! F*** this b*tch, you as*hole!", "Oh shit! Fuck this bitch, you asshole!")]
    [InlineData("f*ck", "fuck")]
    [InlineData("f**k", "fuck")]
    [InlineData("fu*k", "fuck")]
    [InlineData("f***", "fuck")]
    [InlineData("f*cking", "fucking")]
    [InlineData("f***ing", "fucking")]
    [InlineData("f*ckin", "fuckin")]
    [InlineData("motherf*ckin", "motherfuckin")]
    [InlineData("motherf*ck", "motherfuck")]
    [InlineData("motherf*cker", "motherfucker")]
    [InlineData("m*therf*cker", "motherfucker")]
    [InlineData("clusterf*ck", "clusterfuck")]
    [InlineData("sh**", "shit")]
    [InlineData("s**t", "shit")]
    [InlineData("s*it", "shit")]
    [InlineData("sh*tty", "shitty")]
    [InlineData("sh*tting", "shitting")]
    [InlineData("sh*thead", "shithead")]
    [InlineData("bullsh*t", "bullshit")]
    [InlineData("bulls**t", "bullshit")]
    [InlineData("apesh*t", "apeshit")]
    [InlineData("b*tches", "bitches")]
    [InlineData("b*tchy", "bitchy")]
    [InlineData("dumb*ss", "dumbass")]
    [InlineData("a**", "ass")]
    [InlineData("a*s", "ass")]
    [InlineData("jacka**", "jackass")]
    [InlineData("a*sed", "assed")]
    [InlineData("d*mn", "damn")]
    [InlineData("d*mmit", "dammit")]
    [InlineData("g*ddamn", "goddamn")]
    [InlineData("godd*mned", "goddamned")]
    [InlineData("h*ll", "hell")]
    [InlineData("c*nt", "cunt")]
    [InlineData("c*cksucker", "cocksucker")]
    [InlineData("d*ckhead", "dickhead")]
    [InlineData("p*ssed", "pissed")]
    [InlineData("p*ssy", "pussy")]
    [InlineData("pu*sy", "pussy")]
    [InlineData("b*stard", "bastard")]
    [InlineData("wh*re", "whore")]
    [InlineData("sl*t", "slut")]
    [InlineData("sl*tty", "slutty")]
    [InlineData("s*x", "sex")]
    [InlineData("s*xual", "sexual")]
    [InlineData("k*lling", "killing")]
    [InlineData("k*ller", "killer")]
    [InlineData("r*pe", "rape")]
    [InlineData("r*pist", "rapist")]
    [InlineData("p*rn", "porn")]
    [InlineData("n*ked", "naked")]
    [InlineData("m*rder", "murder")]
    [InlineData("su*cide", "suicide")]
    [InlineData("F*CK THIS", "Fuck this")]
    public void Censored_profanity_is_uncensored(string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("*hell* and *ass* stay")]
    [InlineData("class passing")]
    [InlineData("**bold** stays")]
    public void Uncensor_never_touches_uncensored_or_italic_words(string text)
    {
        Assert.Equal(text, SpeechNormalizer.Normalize(text));
    }

    [Theory]
    [InlineData("the \u2588\u2588\u2588 Plan", "the redacted Plan")]
    [InlineData("\u2588\u2588\u2588\u2588\u2588\u2588 Information Form", "redacted Information Form")]
    [InlineData("[Race: *****]", "[Race: redacted]")]
    [InlineData("[****] is gone.", "[redacted] is gone.")]
    [InlineData("(****) is gone.", "(redacted) is gone.")]
    [InlineData("\"****\" is gone.", "\"redacted\" is gone.")]
    public void Redaction_blocks_read_as_redacted(string text, string expected)
    {
        Assert.Equal(expected, SpeechNormalizer.Normalize(text));
    }

    [Fact]
    public void Progress_bars_keep_their_percentage_instead_of_becoming_redacted()
    {
        string result = SpeechNormalizer.Normalize("[\u25AE\u25AE\u25AF\u25AF\u25AF 40%]");

        Assert.Contains("40 percent", result);
        Assert.DoesNotContain("redacted", result);
    }

    [Theory]
    [InlineData("[Sonic Bomb] * 24", "[Sonic Bomb] times 24")]
    [InlineData("Special Item * 5", "Special Item times 5")]
    [InlineData("1~2", "1 to 2")]
    [InlineData("Lv. 12", "Level 12")]
    [InlineData("an arc of 150\u00B0 and 20m.", "an arc of 150 degrees and 20m.")]
    [InlineData("1 Endurance = 15 Max HP", "1 Endurance equals 15 Max HP")]
    [InlineData("+1 Endurance", "plus 1 Endurance")]
    [InlineData("Item #12 drops", "Item number 12 drops")]
    [InlineData("What\u203D", "What?!")]
    [InlineData("Snatch \u2192 Analyze \u2192 Build", "Snatch, Analyze, Build")]
    [InlineData("Lv. 1 -> Lv. 2", "Level 1 to Level 2")]
    [InlineData("Lv. 1 \u2192 Lv. 2 \u2192 Lv. 3", "Level 1, Level 2, Level 3")]
    [InlineData("1.5 \u2192 2.5 \u2192 3.5", "1.5, 2.5, 3.5")]
    [InlineData("Black Bone Valley -> Black Ghost Valley", "Black Bone Valley to Black Ghost Valley")]
    public void Semantic_shorthands_expand_to_spoken_words(string text, string expected)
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
