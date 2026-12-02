using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The offset-tracking sentence splitter at the online-analysis seam: every sentence line
/// carries its source span, and long sentences and paragraphs stay under the character caps.
/// </summary>
public sealed class SentenceSplitterTests
{
    [Fact]
    public void Estimate_tokens_uses_one_token_per_four_chars_rounded_up()
    {
        Assert.Equal(1, SentenceSplitter.EstimateTokens("abcd"));
        Assert.Equal(2, SentenceSplitter.EstimateTokens("abcde"));
        Assert.Equal(0, SentenceSplitter.EstimateTokens(string.Empty));
    }

    [Fact]
    public void Split_keeps_english_sentences_on_their_own_spans()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("Hello world. Bye.\nSecond line here.");

        Assert.Equal(
        [
            new SplitSentence("Hello world.", new SourceSpan(0, 0, 12)),
            new SplitSentence("Bye.", new SourceSpan(0, 13, 17)),
            new SplitSentence("Second line here.", new SourceSpan(1, 18, 35)),
        ],
        sentences);
    }

    [Fact]
    public void Split_keeps_quoted_dialogue_together()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("«Привет!» — сказал он. Она кивнула.");

        Assert.Equal(2, sentences.Count);
        Assert.Equal("«Привет!» — сказал он.", sentences[0].Text);
        Assert.Equal("Она кивнула.", sentences[1].Text);
        Assert.Equal(sentences[0].Span.CharEnd, sentences[1].Span.CharStart - 1);
    }

    [Theory]
    [InlineData("\"She is 5'2\", right?\" \"No,\" he said.", "\"She is 5'2\", right?\"", "\"No,\" he said.")]
    [InlineData("\"He is 5’11\", right?\" \"No,\" he said.", "\"He is 5’11\", right?\"", "\"No,\" he said.")]
    [InlineData("\"He is 5'2.\" He nodded.", "\"He is 5'2.\"", "He nodded.")]
    [InlineData("\"He is 5'2.\" he nodded.", "\"He is 5'2.\" he nodded.")]
    public void Split_keeps_a_measurement_inside_dialogue_from_splitting_it(string text, params string[] expected)
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text);

        Assert.Equal(expected, sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_separates_a_closed_quote_from_a_capitalized_action_beat()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "“Yessir.” Grant points at an entry on his resume.");

        Assert.Equal(
        [
            "“Yessir.”",
            "Grant points at an entry on his resume.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_splits_a_question_close_quote_before_a_capitalized_beat()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "“What?” He points at the screen.");

        Assert.Equal(
        [
            "“What?”",
            "He points at the screen.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_keeps_an_exclamation_mark_with_a_lowercase_speech_tag()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "“Hello!” she shouted.");

        Assert.Equal(["“Hello!” she shouted."], sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_keeps_any_lowercase_continuation_after_a_strong_break()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "\"Wait!\" he yelled. \"Why?\" she informed him. \"Run!\" the boy spoke.");

        Assert.Equal(
        [
            "\"Wait!\" he yelled.",
            "\"Why?\" she informed him.",
            "\"Run!\" the boy spoke.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_separates_an_uppercase_non_tag_verb_after_a_strong_break()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "\"Leave!\" She informed him. \"Stop!\" She spoke.");

        Assert.Equal(
        [
            "\"Leave!\"",
            "She informed him.",
            "\"Stop!\"",
            "She spoke.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_ignores_an_inch_mark_when_ending_sentences()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "She was 5'2\" tall. She left.");

        Assert.Equal(
        [
            "She was 5'2\" tall.",
            "She left.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_keeps_dialogue_with_an_inch_mark_on_its_own_sentence()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "\"She is 5'2\" tall.\" She left.");

        Assert.Equal(
        [
            "\"She is 5'2\" tall.\"",
            "She left.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_keeps_a_question_mark_with_a_proper_name_speech_tag()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "“Did you sleep well?” Mara asked.");

        Assert.Equal(["“Did you sleep well?” Mara asked."], sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_keeps_straight_quote_speech_tags_together()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "\"Hello.\" Grant says. \"Hello.\" he says. \"Who spoke?\" a voice asked.");

        Assert.Equal(
        [
            "\"Hello.\" Grant says.",
            "\"Hello.\" he says.",
            "\"Who spoke?\" a voice asked.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_keeps_an_em_dash_russian_tag_with_the_quote()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "«Привет!» — сказал он.");

        Assert.Equal(["«Привет!» — сказал он."], sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_skips_blank_lines_but_keeps_later_offsets()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("First here.\n\nSecond here.");

        Assert.Equal(2, sentences.Count);
        Assert.Equal(new SourceSpan(0, 0, 11), sentences[0].Span);
        Assert.Equal(new SourceSpan(0, 13, 25), sentences[1].Span);
    }

    [Fact]
    public void Split_keeps_a_digit_led_line_when_it_has_letters_or_digits()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("12345 !!! ??? ...");

        Assert.Equal(["12345 !!! ??? ..."], sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_breaks_long_sentences_on_comma_boundaries()
    {
        string text = new string('a', 290) + "," + new string('b', 290);
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text);

        Assert.True(sentences.Count >= 2);
        Assert.All(sentences, sentence => Assert.True(sentence.Text.Length <= SentenceSplitter.MaxSentenceChars));
        Assert.Equal(text.Length, sentences.Sum(sentence => sentence.Text.Length) + 1);
    }

    [Fact]
    public void Split_force_splits_paragraphs_past_the_cap()
    {
        string text = new('a', 2100);
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text);

        Assert.Equal(2, sentences.Count);
        Assert.Equal(new('a', 2000), sentences[0].Text);
        Assert.Equal(new('a', 100), sentences[1].Text);
        Assert.Equal(new SourceSpan(0, 0, 2000), sentences[0].Span);
        Assert.Equal(new SourceSpan(0, 2000, 2100), sentences[1].Span);
    }

    [Fact]
    public void Split_uses_blank_lines_to_separate_a_fused_quote_from_narration()
    {
        string quote = "\"Six hours. No more.\"";
        string narration = "Simon was half-convinced that the man was a secret Chronomancer of some kind.";
        string text = quote + "\n\n" + narration;

        Assert.Equal([0, quote.Length + 2], CalibreText.ParagraphStarts(text));
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text);

        Assert.True(sentences.Count >= 2);
        Assert.Equal(quote, sentences[0].Text);
        Assert.Equal(narration, sentences[1].Text);
        Assert.Equal(new SourceSpan(0, 0, quote.Length), sentences[0].Span);
        Assert.Equal(new SourceSpan(0, quote.Length + 2, text.Length), sentences[1].Span);
        foreach (SplitSentence sentence in sentences)
        {
            Assert.Equal(sentence.Text, text.Substring(sentence.Span.CharStart, sentence.Span.CharEnd - sentence.Span.CharStart));
        }
    }

    [Fact]
    public void Split_keeps_single_newline_sentences_in_one_paragraph()
    {
        const string text = "\"Hello,\" said Alice.\nThe wind moved through the trees.";

        Assert.Equal([0], CalibreText.ParagraphStarts(text));
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text);
        Assert.Equal(2, sentences.Count);
        Assert.Equal(new SourceSpan(0, 0, 20), sentences[0].Span);
        Assert.Equal(new SourceSpan(1, 21, text.Length), sentences[1].Span);
    }

    [Fact]
    public void Every_sentence_span_round_trips_through_the_source_text()
    {
        string text = "First sentence here.\nSecond line with more words here.";
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text);

        Assert.NotEmpty(sentences);
        foreach (SplitSentence sentence in sentences)
        {
            Assert.True(sentence.Span.CharStart >= 0);
            Assert.True(sentence.Span.CharEnd <= text.Length);
            Assert.True(sentence.Span.CharStart < sentence.Span.CharEnd);
            Assert.Equal(sentence.Text, text.Substring(sentence.Span.CharStart, sentence.Span.CharEnd - sentence.Span.CharStart));
        }
    }

    [Fact]
    public void Split_ends_a_sentence_at_a_mixed_closer()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "He said “yes\". Then he left.");

        Assert.Equal(
        [
            "He said “yes\".",
            "Then he left.",
        ],
        sentences.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Split_does_not_open_a_quote_on_a_decade_elision()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "A VHS copy sat beside a stack of ‘90s sitcom box sets. He left.");

        Assert.Equal(
        [
            "A VHS copy sat beside a stack of ‘90s sitcom box sets.",
            "He left.",
        ],
        sentences.Select(sentence => sentence.Text));
    }
}
