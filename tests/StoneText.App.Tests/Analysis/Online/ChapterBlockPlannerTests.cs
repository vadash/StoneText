using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The chapter-aligned planner beside the old assign path: one chapter never shares a block,
/// only a chapter over the hard cap splits, sentence keying follows quote spans, and the
/// book-wide sentence index plus chapter-local span always map back to the source text.
/// </summary>
public sealed class ChapterBlockPlannerTests
{
    [Fact]
    public void Plan_exposes_the_chapter_packing_budgets()
    {
        Assert.Equal(4000, ChapterBlockPlanner.TargetTokens);
        Assert.Equal(6000, ChapterBlockPlanner.HardCapTokens);
        Assert.Equal(40, ChapterBlockPlanner.TargetKeyedLines);
        Assert.Equal(55, ChapterBlockPlanner.HardCapKeyedLines);
        Assert.Equal(20, ChapterBlockPlanner.OverlapSentenceCount);
        Assert.Equal(2500, ChapterBlockPlanner.PromptOverheadTokens);
    }

    [Fact]
    public void Plan_with_a_small_input_token_budget_keeps_blocks_overhead_safe()
    {
        const int maxInputTokens = 5000;
        int budget = maxInputTokens - ChapterBlockPlanner.PromptOverheadTokens;
        Chapter chapter = LongChapter(0, 50, quoted: true, fill: 900);

        IReadOnlyList<ChapterBlock> normal = ChapterBlockPlanner.Plan([chapter]);
        IReadOnlyList<ChapterBlock> small = ChapterBlockPlanner.Plan([chapter], maxInputTokens);

        Assert.True(small.Count > normal.Count);
        Assert.All(small, block => Assert.True(Tokens(block) <= budget));
        Assert.All(
            small,
            block => Assert.True(Tokens(block) + ChapterBlockPlanner.PromptOverheadTokens <= maxInputTokens));
        Assert.All(small, block => Assert.True(KeyedCount(block) <= ChapterBlockPlanner.TargetKeyedLines));
        Assert.Equal(
            SentenceSplitter.SplitIntoSentences(chapter.Text).Count,
            small.Sum(block => block.Sentences.Count));
    }

    [Fact]
    public void Plan_with_a_normal_input_token_budget_keeps_the_default_packing()
    {
        Chapter chapter = LongChapter(0, 100, quoted: true);

        IReadOnlyList<ChapterBlock> defaults = ChapterBlockPlanner.Plan([chapter]);
        IReadOnlyList<ChapterBlock> explicitBudget = ChapterBlockPlanner.Plan([chapter], 16000);

        Assert.Equal(Describe(defaults), Describe(explicitBudget));
    }

    [Fact]
    public void Plan_keeps_every_chapter_in_its_own_block_even_when_tiny()
    {
        Chapter first = new(0, "\"Hello,\" said Alice.");
        Chapter second = new(1, "\"Hi,\" said Bob.");

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([second, first]);

        Assert.Equal(2, blocks.Count);
        Assert.Equal([0, 1], blocks.Select(block => block.SpineIndex));
        Assert.All(blocks, block => Assert.Single(block.Sentences));
        Assert.Equal(0, blocks[0].SentenceStartIndex);
        Assert.Equal(1, blocks[1].SentenceStartIndex);
        Assert.All(
            blocks,
            block => Assert.All(block.Sentences, sentence => Assert.Equal(block.SpineIndex, sentence.Span.SpineIndex)));
    }

    [Fact]
    public void Plan_splits_only_a_chapter_over_the_hard_keyed_line_cap_not_at_the_target()
    {
        Chapter target = LongChapter(0, ChapterBlockPlanner.TargetKeyedLines, quoted: true);
        Chapter atCap = LongChapter(0, ChapterBlockPlanner.HardCapKeyedLines, quoted: true);
        Chapter overCap = LongChapter(0, ChapterBlockPlanner.HardCapKeyedLines + 1, quoted: true);

        Assert.Single(ChapterBlockPlanner.Plan([target]));
        Assert.Single(ChapterBlockPlanner.Plan([atCap]));

        IReadOnlyList<ChapterBlock> overCapBlocks = ChapterBlockPlanner.Plan([overCap]);

        Assert.True(overCapBlocks.Count > 1);
        Assert.All(
            overCapBlocks,
            block => Assert.True(KeyedCount(block) <= ChapterBlockPlanner.TargetKeyedLines));
        Assert.Equal(
            SentenceSplitter.SplitIntoSentences(overCap.Text).Count,
            overCapBlocks.Sum(block => block.Sentences.Count));
    }

    [Fact]
    public void Plan_splits_a_chapter_over_the_token_cap_below_the_keyed_line_cap()
    {
        Chapter chapter = LongChapter(0, 50, quoted: true, fill: 900);

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);

        Assert.True(blocks.Count > 1);
        Assert.All(blocks, block => Assert.True(Tokens(block) <= ChapterBlockPlanner.TargetTokens));
        Assert.All(
            blocks,
            block => Assert.True(KeyedCount(block) <= ChapterBlockPlanner.TargetKeyedLines));
    }

    [Fact]
    public void Plan_splits_a_long_chapter_sequentially_with_a_twenty_sentence_overlap()
    {
        Chapter chapter = LongChapter(0, 100, quoted: true);
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(chapter.Text);

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);

        Assert.True(blocks.Count > 1);
        Assert.Equal(0, blocks[0].SentenceStartIndex);
        Assert.Empty(blocks[0].OverlapSentences);
        for (int index = 1; index < blocks.Count; index++)
        {
            ChapterBlock previous = blocks[index - 1];
            ChapterBlock current = blocks[index];
            Assert.Equal(
                previous.SentenceStartIndex + previous.Sentences.Count,
                current.SentenceStartIndex);
            Assert.Equal(ChapterBlockPlanner.OverlapSentenceCount, current.OverlapSentences.Count);
            Assert.Equal(
                sentences
                    .Skip(current.SentenceStartIndex - ChapterBlockPlanner.OverlapSentenceCount)
                    .Take(ChapterBlockPlanner.OverlapSentenceCount)
                    .Select(sentence => sentence.Text),
                current.OverlapSentences);
        }

        Assert.All(blocks, block => Assert.True(Tokens(block) <= ChapterBlockPlanner.HardCapTokens));
        Assert.All(
            blocks,
            block => Assert.All(
                block.Sentences,
                sentence => Assert.Equal(
                    sentence.Text,
                    chapter.Text.Substring(sentence.Span.CharStart, sentence.Span.CharEnd - sentence.Span.CharStart))));
    }

    [Fact]
    public void Plan_never_carries_overlap_across_a_chapter_boundary()
    {
        Chapter first = LongChapter(0, 100, quoted: true);
        Chapter second = LongChapter(1, 100, quoted: true);
        int firstSentenceCount = SentenceSplitter.SplitIntoSentences(first.Text).Count;

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([second, first]);
        ChapterBlock[] secondChapterBlocks = blocks.Where(block => block.SpineIndex == 1).ToArray();

        Assert.Empty(secondChapterBlocks[0].OverlapSentences);
        Assert.Equal(firstSentenceCount, secondChapterBlocks[0].SentenceStartIndex);
        Assert.All(
            secondChapterBlocks,
            block => Assert.All(block.Sentences, sentence => Assert.Equal(1, sentence.Span.SpineIndex)));
    }

    [Fact]
    public void Plan_keys_only_sentences_that_overlap_a_quote_span()
    {
        Chapter chapter = new(
            0,
            string.Join(
                "\n",
                "\"Almost,\" he replied, checking the green indicator.",
                "He folded his hands in his lap.",
                "\"Tell Ajax to hold the outer gate.\"",
                "\"On it, Majesty!\" a guard near the hatch barked.",
                "[Alert: Docking Bay 4 Pressurized]"));

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);

        ChapterBlock block = Assert.Single(blocks);
        Assert.Equal(5, block.Sentences.Count);
        Assert.Equal([true, false, true, true, true], block.Sentences.Select(sentence => sentence.Key is not null));
        Assert.Equal(
            block.Sentences.Count(sentence => sentence.Key is not null),
            block.Sentences.Where(sentence => sentence.Key is not null).Select(sentence => sentence.Key).Distinct().Count());
    }

    [Fact]
    public void Plan_ignores_an_inch_mark_inside_and_outside_dialogue()
    {
        Chapter chapter = new(
            0,
            "\"She is 5'2\" tall,\" he said.\nShe was 5'2\" tall.");

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);

        ChapterBlock block = Assert.Single(blocks);
        Assert.Equal(2, block.Sentences.Count);
        Assert.Equal("\"She is 5'2\" tall,\" he said.", block.Sentences[0].Text);
        Assert.NotNull(block.Sentences[0].Key);
        Assert.Equal("She was 5'2\" tall.", block.Sentences[1].Text);
        Assert.Null(block.Sentences[1].Key);
    }

    [Fact]
    public void Plan_ignores_a_stray_closing_quote_without_an_opener()
    {
        Chapter chapter = new(0, "Hello.\"\n\"Hi,\" she said.");

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);

        ChapterBlock block = Assert.Single(blocks);
        Assert.Equal(2, block.Sentences.Count);
        Assert.Null(block.Sentences[0].Key);
        Assert.NotNull(block.Sentences[1].Key);
    }

    [Fact]
    public void Plan_closes_a_repeated_left_single_quote_instead_of_keying_the_paragraph()
    {
        Chapter chapter = new(
            0,
            "Simon would rather have brought Shabram and Aegio, but appearing with ‘Elsa Nightingale‘ wouldn’t raise any suspicions. He had things to discuss with her too.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.NotNull(block.Sentences[0].Key);
        Assert.Null(block.Sentences[1].Key);
    }

    [Fact]
    public void Plan_keys_both_utterances_around_an_inch_mark()
    {
        Chapter chapter = new(0, "\"She is 5'2\", right?\" \"No,\" he said.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.All(block.Sentences, sentence => Assert.NotNull(sentence.Key));
    }

    [Fact]
    public void Plan_exposes_outer_utterance_spans_clamped_to_each_sentence()
    {
        const string greeting = "\"Hello,\" said Alice.";
        const string split = "\"Almost,\" Grant replied, \"let's go.\"";
        const string systemLine = "A chime rang: [Level Up!]";
        Chapter chapter = new(0, greeting + "\n" + split + "\n" + systemLine);
        IReadOnlyList<KeyedSentence> sentences = ChapterBlockPlanner.Plan([chapter])
            .Single()
            .Sentences;

        Assert.Equal(
            ["\"Hello,\"", "\"Almost,\"", "\"let's go.\"", "[Level Up!]"],
            sentences.SelectMany(sentence => sentence.UtteranceSpans)
                .Select(span => chapter.Text[span.CharStart..span.CharEnd]));
        Assert.All(
            sentences,
            sentence => Assert.All(
                sentence.UtteranceSpans,
                span =>
                {
                    Assert.Equal(chapter.SpineIndex, span.SpineIndex);
                    Assert.InRange(span.CharStart, sentence.Span.CharStart, sentence.Span.CharEnd);
                    Assert.InRange(span.CharEnd, sentence.Span.CharStart, sentence.Span.CharEnd);
                }));
    }

    [Fact]
    public void Plan_emits_only_the_outer_span_for_nested_quotes()
    {
        const string line = "“She said, «Bonjour» calmly.”";
        Chapter chapter = new(0, line + "\nThe rain keeps falling.");
        KeyedSentence quoted = ChapterBlockPlanner.Plan([chapter])
            .Single()
            .Sentences[0];

        SourceSpan span = Assert.Single(quoted.UtteranceSpans);
        Assert.Equal(line, chapter.Text[span.CharStart..span.CharEnd]);
    }

    [Fact]
    public void Plan_clips_split_long_quote_pieces_to_their_own_sentence()
    {
        string dialogue = "\"" + new string('a', 290) + "," + new string('b', 290) + ".\"";
        Chapter chapter = new(0, dialogue);
        IReadOnlyList<KeyedSentence> sentences = ChapterBlockPlanner.Plan([chapter])
            .Single()
            .Sentences;

        Assert.True(sentences.Count > 1);
        Assert.All(
            sentences,
            sentence =>
            {
                SourceSpan span = Assert.Single(sentence.UtteranceSpans);
                Assert.Equal(sentence.Span, span);
                Assert.Equal(sentence.Text, dialogue[span.CharStart..span.CharEnd]);
            });
    }

    [Fact]
    public void Plan_defaults_unquoted_utterance_spans_to_the_sentence_span()
    {
        Chapter chapter = new(0, "He nodded.\n\"Hello,\" said Alice.");
        KeyedSentence narration = ChapterBlockPlanner.Plan([chapter])
            .Single()
            .Sentences[0];

        Assert.Null(narration.Key);
        Assert.Equal([narration.Span], narration.UtteranceSpans);
    }

    [Fact]
    public void Plan_leaves_number_brackets_and_dividers_bare()
    {
        Chapter chapter = new(0, "[1]\nThe divider <---> glows.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.All(block.Sentences, sentence => Assert.Null(sentence.Key));
    }

    [Fact]
    public void Plan_keys_lettered_brackets_and_telepathy_spans()
    {
        Chapter chapter = new(0, "[Quest complete]\n<Can you hear me?>");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.All(block.Sentences, sentence => Assert.NotNull(sentence.Key));
    }

    [Fact]
    public void Plan_keys_standalone_and_sentence_final_italic_spans_and_skips_mid_sentence_emphasis()
    {
        Chapter chapter = new(
            0,
            string.Join(
                "\n",
                "*I cannot go back*",
                "*The door opened*",
                "He thought, *The door stays shut.*",
                "*My hands were cold*",
                "*The first item (i) is done*",
                "He was *very* angry.",
                "Mara cried *lock the heavy gate behind them*",
                "He whispered, *lock the gate now.*"));

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(8, block.Sentences.Count);
        Assert.Equal(
            [true, true, true, true, true, false, true, true],
            block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_keys_every_piece_of_a_split_long_quote()
    {
        string dialogue = "\"" + new string('a', 290) + "," + new string('b', 290) + ".\"";
        Chapter chapter = new(0, dialogue);

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.True(block.Sentences.Count > 1);
        Assert.All(block.Sentences, sentence => Assert.NotNull(sentence.Key));
    }

    [Fact]
    public void Plan_does_not_carry_a_dropped_closer_into_narration()
    {
        Chapter chapter = new(0, "\"One, he said.\n\nNext narration.\n\n\"Two.\"");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(3, block.Sentences.Count);
        Assert.Equal([true, false, true], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Theory]
    [InlineData("\"One, he said.")]
    [InlineData("“One, he said.")]
    [InlineData("„One, he said.")]
    [InlineData("«One, he said.")]
    public void Plan_ends_an_unclosed_quote_at_its_line(string opening)
    {
        Chapter chapter = new(0, opening + "\n\nNext narration.\n\nTwo.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(3, block.Sentences.Count);
        Assert.Equal([true, false, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Theory]
    [InlineData("\"One.\n\n\"Two.\n\nNext.")]
    [InlineData("“One.\n\n“Two.\n\nNext.")]
    [InlineData("„One.\n\n„Two.\n\nNext.")]
    [InlineData("«One.\n\n«Two.\n\nNext.")]
    public void Plan_keys_a_repeated_opener_on_each_quoted_paragraph(string text)
    {
        Chapter chapter = new(0, text);

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(3, block.Sentences.Count);
        Assert.Equal([true, true, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_keys_each_line_from_its_own_quote_state()
    {
        Chapter chapter = new(
            0,
            string.Join(
                "\n",
                "\"I cannot stop.",
                "The rain keeps falling.",
                "\"New day,\" she said.",
                "Narration after."));

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(4, block.Sentences.Count);
        Assert.Equal(
            [true, false, true, false],
            block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_does_not_treat_a_straight_apostrophe_as_a_quote_marker()
    {
        Chapter chapter = new(0, "\"I can't stop,\" she said. The rain keeps falling.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Equal([true, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_does_not_treat_a_typographic_apostrophe_as_a_quote_marker()
    {
        Chapter chapter = new(0, "\"I can\u2019t stop,\" she said. The rain keeps falling.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Equal([true, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_keeps_nested_single_quotes_from_carrying_into_narration()
    {
        Chapter chapter = new(0, "“Wait, ‘hello’ she said.”\nThe rain keeps falling.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Equal([true, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_keeps_nested_guillemets_inside_double_quotes()
    {
        Chapter chapter = new(0, "“She said, «Bonjour» calmly.”\nThe rain keeps falling.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Equal([true, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_closes_curly_single_quoted_dialogue_at_its_closing_mark()
    {
        Chapter chapter = new(0, "‘Don’t go,’ she said.\nThe rain keeps falling.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Equal([true, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_stops_an_unclosed_curly_single_quote_at_the_paragraph_end()
    {
        Chapter chapter = new(0, "‘Twas the night before Christmas.\nThe wind howled.\nHe smiled.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(3, block.Sentences.Count);
        Assert.Equal([true, false, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_keys_cyrillic_guillemet_dialogue()
    {
        Chapter chapter = new(0, "«Привет,» — сказал он.\nОн кивнул.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Equal([true, false], block.Sentences.Select(sentence => sentence.Key is not null));
    }

    [Fact]
    public void Plan_keeps_book_wide_indexes_and_chapter_local_spans_in_step()
    {
        Chapter later = new(7, "\"Hello,\" she said.\nNarration.");
        Chapter earlier = new(3, "One.\nTwo.");

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([later, earlier]);

        Assert.Equal([3, 7], blocks.Select(block => block.SpineIndex));
        Assert.Equal(0, blocks[0].SentenceStartIndex);
        Assert.Equal(2, blocks[1].SentenceStartIndex);
        Assert.Equal([false, false], blocks[0].Sentences.Select(sentence => sentence.Key is not null));
        Assert.Equal([true, false], blocks[1].Sentences.Select(sentence => sentence.Key is not null));
        foreach (ChapterBlock block in blocks)
        {
            Chapter chapter = block.SpineIndex == 3 ? earlier : later;
            Assert.All(
                block.Sentences,
                sentence =>
                {
                    Assert.Equal(block.SpineIndex, sentence.Span.SpineIndex);
                    Assert.Equal(
                        sentence.Text,
                        chapter.Text.Substring(sentence.Span.CharStart, sentence.Span.CharEnd - sentence.Span.CharStart));
                });
        }
    }

    [Fact]
    public void Plan_keeps_overlap_keys_read_only()
    {
        Chapter chapter = LongChapter(0, 100, quoted: true);

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);
        ChapterBlock second = blocks[1];
        HashSet<string> assignableKeys = second.Sentences
            .Where(sentence => sentence.Key is not null)
            .Select(sentence => sentence.Key!)
            .ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<string> overlapKeys = PromptTopology.BuildOverlapKeys(second.OverlapSentences);

        Assert.Equal(second.Sentences.Count, second.Sentences.Count(sentence => sentence.Key is not null));
        Assert.Equal(assignableKeys.Count, second.Sentences.Count(sentence => sentence.Key is not null));
        Assert.All(overlapKeys, key => Assert.DoesNotContain(key, assignableKeys));
        Assert.Equal(
            "<prev>\n" + string.Join("\n", second.OverlapSentences) + "\n</prev>",
            PromptTopology.FormatOverlapContext(second.OverlapSentences));
    }

    [Fact]
    public void Plan_mints_the_same_keys_for_the_same_input()
    {
        Chapter first = new(0, "\"Hello,\" said Alice.\nNarration.\n*I cannot*");
        Chapter second = new(1, "[Alert: Hatch open]\n«Привет!» — сказал он.");
        Chapter[] chapters = [first, second];

        IReadOnlyList<ChapterBlock> once = ChapterBlockPlanner.Plan(chapters);
        IReadOnlyList<ChapterBlock> twice = ChapterBlockPlanner.Plan(chapters);

        Assert.Equal(Describe(once), Describe(twice));
    }

    [Fact]
    public void Plan_never_keys_the_chapter_heading_line()
    {
        const string title = "Chapter 9: The “Manuals” are Missing Vital Information!";
        Chapter chapter = new(2, title + "\n\n\"Hello,\" said John.", title);

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Null(block.Sentences[0].Key);
        Assert.NotNull(block.Sentences[1].Key);
    }

    [Fact]
    public void Plan_does_not_let_an_unclosed_heading_quote_key_the_chapter()
    {
        const string title = "Chapter 1: She said “hi";
        Chapter chapter = new(0, title + "\n\nHe left.", title);

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.All(block.Sentences, sentence => Assert.Null(sentence.Key));
    }

    [Fact]
    public void Plan_masks_a_heading_after_leading_blank_lines()
    {
        const string title = "Chapter 9: The “Manuals” are Missing Vital Information!";
        Chapter chapter = new(0, "\n\n" + title + "\n\n\"Hello,\" said John.", title);

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.Null(block.Sentences[0].Key);
        Assert.NotNull(block.Sentences[1].Key);
    }

    [Fact]
    public void Plan_does_not_mask_a_title_that_opens_the_first_sentence()
    {
        Chapter chapter = new(0, "Chapter “One” Extra.\n\n\"Hi,\" she said.", "Chapter “One”");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.NotNull(block.Sentences[0].Key);
        Assert.NotNull(block.Sentences[1].Key);
    }

    [Fact]
    public void Plan_leaves_a_decade_elision_untouched()
    {
        Chapter chapter = new(0, "A VHS copy sat beside a stack of ‘90s sitcom box sets.\n\nHe left.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.All(block.Sentences, sentence => Assert.Null(sentence.Key));
    }

    [Fact]
    public void Plan_does_not_key_narration_after_a_mixed_closer()
    {
        Chapter chapter = new(
            0,
            "There were “many Spanish-speaking people in the world\".\n\nWhat is the point?\n\nShe left.\n\n“Real dialogue.”");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(4, block.Sentences.Count);
        Assert.NotNull(block.Sentences[0].Key);
        Assert.Null(block.Sentences[1].Key);
        Assert.Null(block.Sentences[2].Key);
        Assert.NotNull(block.Sentences[3].Key);
    }

    [Fact]
    public void Plan_keeps_a_nested_straight_quote_inside_curly_dialogue()
    {
        Chapter chapter = new(0, "“He called it \"wow\" and left.”\n\nShe nodded.");

        ChapterBlock block = Assert.Single(ChapterBlockPlanner.Plan([chapter]));

        Assert.Equal(2, block.Sentences.Count);
        Assert.NotNull(block.Sentences[0].Key);
        Assert.Null(block.Sentences[1].Key);
    }

    [Fact]
    public void Plan_ends_the_malformed_gate_traveler_quote_at_its_line()
    {
        Chapter chapter = FixtureChapter("gate-traveler/02-mapping-the-new-reality.json");
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(chapter.Text);

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);
        KeyedSentence[] planned = blocks.SelectMany(block => block.Sentences).ToArray();

        Assert.Single(blocks);
        Assert.Equal(29, planned.Count(sentence => sentence.Key is not null));
        Assert.Equal(sentences.Select(sentence => sentence.Text), planned.Select(sentence => sentence.Text));

        int malformed = Array.FindIndex(
            planned,
            sentence => sentence.Text.Contains("Useless algorithm", StringComparison.Ordinal));
        int stop = Array.FindIndex(
            planned,
            malformed,
            sentence => sentence.Text.StartsWith("“Status Screen,”", StringComparison.Ordinal));

        Assert.Equal(99, stop - malformed + 1);
        Assert.NotNull(planned[malformed].Key);
        for (int index = malformed + 1; index < stop; index++)
        {
            KeyedSentence sentence = planned[index];
            bool quoted = sentence.Text.Contains('“', StringComparison.Ordinal)
                || sentence.Text.Contains('‘', StringComparison.Ordinal);
            Assert.Equal(quoted, sentence.Key is not null);
        }
    }

    [Fact]
    public void Plan_splits_the_princess_void_chapter_by_keyed_lines()
    {
        Chapter chapter = FixtureChapter("princess-void/26-callously-stated.json");
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(chapter.Text);

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([chapter]);
        KeyedSentence[] planned = blocks.SelectMany(block => block.Sentences).ToArray();

        Assert.True(blocks.Count > 1);
        Assert.True(
            planned.Sum(sentence => SentenceSplitter.EstimateTokens(sentence.Text))
            <= ChapterBlockPlanner.HardCapTokens);
        Assert.All(
            blocks,
            block => Assert.True(KeyedCount(block) <= ChapterBlockPlanner.TargetKeyedLines));
        Assert.Equal(sentences.Select(sentence => sentence.Text), planned.Select(sentence => sentence.Text));
    }

    [Fact]
    public void Plan_keeps_the_villain_inch_mark_sentence_unkeyed()
    {
        Chapter chapter = FixtureChapter("villain/12-chapter-12.json");

        KeyedSentence[] sentences = ChapterBlockPlanner.Plan([chapter])
            .SelectMany(block => block.Sentences)
            .ToArray();

        KeyedSentence sentence = Assert.Single(
            sentences,
            sentence => sentence.Text.Contains("5'2\"", StringComparison.Ordinal));
        Assert.Null(sentence.Key);
    }

    [Fact]
    public void Plan_keys_the_sky_pride_full_sized_sentence()
    {
        Chapter chapter = FixtureChapter("sky-pride/14-dressing-human.json");

        KeyedSentence[] sentences = ChapterBlockPlanner.Plan([chapter])
            .SelectMany(block => block.Sentences)
            .ToArray();

        KeyedSentence sentence = Assert.Single(
            sentences,
            sentence => sentence.Text.Contains("full sized.", StringComparison.Ordinal));
        Assert.NotNull(sentence.Key);
    }

    [Fact]
    public void Plan_keys_a_short_standalone_italic_span_followed_by_terminal_punctuation()
    {
        Chapter chapter = new(0, "He froze.\n*Wait*.");

        KeyedSentence[] sentences = ChapterBlockPlanner.Plan([chapter])
            .SelectMany(block => block.Sentences)
            .ToArray();

        Assert.Equal(2, sentences.Length);
        Assert.Null(sentences[0].Key);
        Assert.NotNull(sentences[1].Key);
    }

    private static Chapter FixtureChapter(string name)
    {
        string path = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "online-chapters", name);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        return new Chapter(
            root.GetProperty("sourceSpine").GetInt32(),
            root.GetProperty("text").GetString()!,
            root.GetProperty("title").GetString());
    }

    private static Chapter LongChapter(int spineIndex, int lineCount, bool quoted, int fill = 0) =>
        new(
            spineIndex,
            string.Join("\n", Enumerable.Range(0, lineCount).Select(index => LongLine(index, quoted, fill))));

    private static string LongLine(int index, bool quoted, int fill)
    {
        string number = index.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
        string body = new('a', fill > 0 ? fill : quoted ? 242 : 246);
        return quoted ? "\"" + number + body + ".\"" : number + body + ".";
    }

    private static int KeyedCount(ChapterBlock block) =>
        block.Sentences.Count(sentence => sentence.Key is not null);

    private static int Tokens(ChapterBlock block) =>
        block.Sentences.Sum(sentence => SentenceSplitter.EstimateTokens(sentence.Text));

    private static IEnumerable<string> Describe(IReadOnlyList<ChapterBlock> blocks) =>
        blocks.SelectMany(block => block.Sentences.Select(
            sentence => block.BlockIndex
                + "|" + block.SpineIndex
                + "|" + block.SentenceStartIndex
                + "|" + string.Join(",", block.OverlapSentences)
                + "|" + sentence.Span.CharStart
                + ":" + sentence.Span.CharEnd
                + "|" + sentence.Key
                + "|" + sentence.Text));
}
