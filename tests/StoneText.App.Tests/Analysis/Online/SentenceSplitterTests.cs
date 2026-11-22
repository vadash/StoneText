using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The offset-tracking sentence splitter at the online-analysis seam: block sizes and overlap
/// widths match the edgetts splitter caps, and every sentence line carries its source span so
/// blocks can shift indices without losing the source position.
/// </summary>
public sealed class SentenceSplitterTests
{
    [Fact]
    public void Split_preserves_the_edgetts_caps_as_named_constants()
    {
        Assert.Equal(4000, SentenceSplitter.BlockTargetTokens);
        Assert.Equal(8000, SentenceSplitter.BlockHardCapTokens);
        Assert.Equal(10, SentenceSplitter.OverlapSentenceCount);
        Assert.Equal(300, SentenceSplitter.MaxSentenceChars);
        Assert.Equal(2000, SentenceSplitter.MaxParagraphChars);
        Assert.Equal(500, SentenceSplitter.MinChunkChars);
        Assert.Equal(0.85, SentenceSplitter.SemanticBreakWarningRatio);
    }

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
            new SplitSentence("Hello world.", new SourceSpan(0, string.Empty, 0, 12)) { Assignable = false },
            new SplitSentence("Bye.", new SourceSpan(0, string.Empty, 13, 17)) { Assignable = false },
            new SplitSentence("Second line here.", new SourceSpan(1, string.Empty, 18, 35)) { Assignable = false },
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

    [Fact]
    public void Split_skips_blank_lines_but_keeps_later_offsets()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("First here.\n\nSecond here.");

        Assert.Equal(2, sentences.Count);
        Assert.Equal(new SourceSpan(0, string.Empty, 0, 11), sentences[0].Span);
        Assert.Equal(new SourceSpan(2, string.Empty, 13, 25), sentences[1].Span);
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
        Assert.Equal(new SourceSpan(0, string.Empty, 0, 2000), sentences[0].Span);
        Assert.Equal(new SourceSpan(0, string.Empty, 2000, 2100), sentences[1].Span);
        Assert.All(sentences, sentence => Assert.False(sentence.Assignable));
    }

    [Fact]
    public void Split_marks_sentences_from_a_quoteless_paragraph_unassignable()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "The wind moved through the trees.\n\"Hello,\" said Alice.");

        Assert.Equal([false, true], sentences.Select(sentence => sentence.Assignable));
    }

    [Fact]
    public void Split_keeps_a_mixed_paragraph_fully_assignable()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "\"Hello,\" said Alice. The wind moved through the trees.");

        Assert.Equal([true, true], sentences.Select(sentence => sentence.Assignable));
    }

    [Fact]
    public void Split_propagates_the_paragraph_quote_mark_through_long_sentence_splits()
    {
        string text = new string('a', 290) + "," + new string('b', 290);
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text);

        Assert.True(sentences.Count >= 2);
        Assert.All(sentences, sentence => Assert.False(sentence.Assignable));
    }

    [Fact]
    public void Blocks_drop_a_scene_divider_only_past_the_warning_threshold()
    {
        IReadOnlyList<SplitSentence> sentences =
        [
            new(new('a', 344), new SourceSpan(0, string.Empty, 0, 344)),
            new("***", new SourceSpan(1, string.Empty, 345, 348)),
            new("After divider.", new SourceSpan(2, string.Empty, 349, 363)),
        ];
        IReadOnlyList<SplitBlock> blocks = SentenceSplitter.SplitIntoBlocks(sentences, 100);

        Assert.Equal(2, blocks.Count);
        Assert.Equal([sentences[0]], blocks[0].Sentences);
        Assert.Equal([sentences[2]], blocks[1].Sentences);
        Assert.Equal(0, blocks[0].SentenceStartIndex);
        Assert.Equal(2, blocks[1].SentenceStartIndex);
    }

    [Fact]
    public void Blocks_keep_a_divider_below_the_warning_threshold()
    {
        IReadOnlyList<SplitSentence> sentences =
        [
            new(new('a', 200), new SourceSpan(0, string.Empty, 0, 200)),
            new("***", new SourceSpan(0, string.Empty, 201, 204)),
            new("After divider.", new SourceSpan(0, string.Empty, 205, 219)),
        ];
        IReadOnlyList<SplitBlock> blocks = SentenceSplitter.SplitIntoBlocks(sentences, 100);

        Assert.Single(blocks);
        Assert.Equal(3, blocks[0].Sentences.Count);
    }

    [Fact]
    public void Blocks_start_the_next_block_at_a_chapter_header()
    {
        IReadOnlyList<SplitSentence> sentences =
        [
            new(new('a', 344), new SourceSpan(0, string.Empty, 0, 344)),
            new("Chapter 5", new SourceSpan(0, string.Empty, 345, 354)),
            new("Content.", new SourceSpan(0, string.Empty, 355, 363)),
        ];
        IReadOnlyList<SplitBlock> blocks = SentenceSplitter.SplitIntoBlocks(sentences, 100);

        Assert.Equal(2, blocks.Count);
        Assert.Equal([sentences[0]], blocks[0].Sentences);
        Assert.Equal("Chapter 5", blocks[1].Sentences[0].Text);
        Assert.Equal(1, blocks[1].SentenceStartIndex);
    }

    [Fact]
    public void Blocks_hard_cut_at_the_token_limit_without_a_break_candidate()
    {
        List<SplitSentence> sentences = [];
        int offset = 0;
        for (int i = 0; i < 6; i++)
        {
            sentences.Add(new SplitSentence(new('d', 200), new SourceSpan(0, string.Empty, offset, offset + 200)));
            offset += 201;
        }

        IReadOnlyList<SplitBlock> blocks = SentenceSplitter.SplitIntoBlocks(sentences, 100);

        Assert.True(blocks.Count >= 2);
        Assert.Equal(0, blocks[0].SentenceStartIndex);
        Assert.Equal(blocks[0].Sentences.Count, blocks[1].SentenceStartIndex);
    }

    [Fact]
    public void Blocks_never_emit_an_empty_block()
    {
        IReadOnlyList<SplitSentence> sentences =
        [
            new(new('a', 344), new SourceSpan(0, string.Empty, 0, 344)),
            new("***", new SourceSpan(0, string.Empty, 345, 348)),
            new("***", new SourceSpan(0, string.Empty, 349, 352)),
            new("Real content.", new SourceSpan(0, string.Empty, 353, 366)),
        ];
        IReadOnlyList<SplitBlock> blocks = SentenceSplitter.SplitIntoBlocks(sentences, 100);

        Assert.Equal(2, blocks.Count);
        Assert.All(blocks, block => Assert.NotEmpty(block.Sentences));
        Assert.Equal([sentences[3]], blocks[1].Sentences);
    }

    [Fact]
    public void Extract_and_assign_blocks_share_the_single_target_and_cap()
    {
        string text = string.Join("\n", Enumerable.Range(0, 40).Select(i => "Sentence number " + i + " carries some words along."));

        IReadOnlyList<SplitBlock> extractBlocks = SentenceSplitter.SplitExtractBlocks(text);
        IReadOnlyList<SplitBlock> assignBlocks = SentenceSplitter.SplitAssignBlocks(text);

        Assert.Equal(extractBlocks.Count, assignBlocks.Count);
        Assert.Equal(
            extractBlocks.SelectMany(block => block.Sentences.Select(sentence => sentence.Text)),
            assignBlocks.SelectMany(block => block.Sentences.Select(sentence => sentence.Text)));
        Assert.All(extractBlocks, block => Assert.True(
            block.Sentences.Sum(sentence => SentenceSplitter.EstimateTokens(sentence.Text)) <= SentenceSplitter.BlockHardCapTokens));
    }

    [Fact]
    public void Split_with_paragraph_breaks_separates_a_fused_quote_from_narration()
    {
        string quote = "\"Six hours. No more.\"";
        string narration = "Simon was half-convinced that the man was a secret Chronomancer of some kind.";
        string text = quote + narration;

        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(text, [quote.Length]);

        Assert.True(sentences.Count >= 2);
        Assert.Equal(quote, sentences[0].Text);
        Assert.Equal(narration, sentences[1].Text);
        Assert.Equal(new SourceSpan(0, string.Empty, 0, quote.Length), sentences[0].Span);
        Assert.Equal(new SourceSpan(0, string.Empty, quote.Length, text.Length), sentences[1].Span);
        foreach (SplitSentence sentence in sentences)
        {
            Assert.Equal(sentence.Text, text.Substring(sentence.Span.CharStart, sentence.Span.CharEnd - sentence.Span.CharStart));
        }
    }

    [Fact]
    public void Split_with_null_or_empty_breaks_matches_the_plain_split()
    {
        const string text = "Hello world. Bye.\nSecond line here.";

        Assert.Equal(SentenceSplitter.SplitIntoSentences(text), SentenceSplitter.SplitIntoSentences(text, null));
        Assert.Equal(SentenceSplitter.SplitIntoSentences(text), SentenceSplitter.SplitIntoSentences(text, []));
    }

    [Fact]
    public void Split_ignores_duplicate_unsorted_and_out_of_range_breaks()
    {
        string quote = "\"Six hours. No more.\"";
        string narration = "Simon was half-convinced that the man was a secret Chronomancer of some kind.";
        string text = quote + narration;

        IReadOnlyList<SplitSentence> clean = SentenceSplitter.SplitIntoSentences(text, [quote.Length]);
        IReadOnlyList<SplitSentence> messy = SentenceSplitter.SplitIntoSentences(
            text, [text.Length + 40, quote.Length, quote.Length, -7, 0, text.Length]);

        Assert.Equal(clean, messy);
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
}
