using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Text;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Lossless chunk planning over canned analyses and chapter texts: the 2,000-scalar limit,
/// separator-priority splits that never lose or duplicate a character, speaker and chapter
/// boundaries that never merge, chapter-final chunks carrying the chapter seam, and the refusal
/// of spans that do not fit their chapter.
/// </summary>
public sealed partial class ChunkPlannerTests
{
    private const int Limit = 2000;

    private static IReadOnlyList<SynthesisChunk> Plan(string chapterText, AnalysisResult? analysis = null, int limit = Limit) =>
        SynthesisChunkPlanner.Plan(
            [new Chapter(0, chapterText)],
            analysis ?? Analysis("[]"),
            limit);

    private static AnalysisResult Analysis(string characters, string unknownSpans = "[]") =>
        ConversionTestSupport.AnalysisFor(characters, unknownSpans);

    [Fact]
    public void A_segment_of_exactly_the_limit_stays_one_chunk()
    {
        string text = new('a', Limit);

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        SynthesisChunk chunk = Assert.Single(chunks);
        Assert.Equal(text, chunk.Text);
        Assert.Equal(Limit, ConversionTestSupport.ScalarCount(chunk.Text));
        Assert.Equal("narrator", chunk.Role);
    }

    [Fact]
    public void A_segment_one_scalar_over_the_limit_splits_by_the_hard_limit()
    {
        string text = new('a', Limit + 1);

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(Limit, ConversionTestSupport.ScalarCount(chunks[0].Text));
        Assert.Equal(1, ConversionTestSupport.ScalarCount(chunks[1].Text));
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Theory]
    [InlineData(1001)]
    public void A_period_inside_the_limit_outranks_a_later_comma(int expectedFirstChunkChars)
    {
        string text = new string('a', 1000) + "." + new string('a', 500) + "," + new string('a', 600);

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Equal(expectedFirstChunkChars, chunks[0].Text.Length);
        Assert.EndsWith(".", chunks[0].Text, StringComparison.Ordinal);
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void A_comma_outranks_a_later_space_when_no_period_precedes_them()
    {
        string text = new string('a', 1000) + "," + new string('a', 600) + " " + new string('a', 600);

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Equal(1001, chunks[0].Text.Length);
        Assert.EndsWith(",", chunks[0].Text, StringComparison.Ordinal);
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void A_space_outranks_the_hard_limit_when_no_period_or_comma_precedes_it()
    {
        string text = new string('a', 1000) + " " + new string('a', 1100);

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Equal(1001, chunks[0].Text.Length);
        Assert.EndsWith(" ", chunks[0].Text, StringComparison.Ordinal);
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void A_hard_limit_split_inside_an_astral_character_never_breaks_the_surrogate_pair()
    {
        string text = new string('a', 1999) + "😀" + "bbb";

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(Limit, ConversionTestSupport.ScalarCount(chunks[0].Text));
        Assert.EndsWith("😀", chunks[0].Text, StringComparison.Ordinal);
        Assert.Equal("bbb", chunks[1].Text);
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.DoesNotContain('\uFFFD', string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void Splitting_a_long_segment_is_lossless_and_chunks_never_exceed_the_limit()
    {
        string text = string.Concat(Enumerable.Repeat("Sentence one has words. Another, and more text; ", 80))
            + string.Concat(Enumerable.Repeat("😀", 40))
            + string.Concat(Enumerable.Repeat(" tail words here", 40));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk =>
        {
            Assert.NotEmpty(chunk.Text);
            Assert.True(ConversionTestSupport.ScalarCount(chunk.Text) <= Limit);
        });
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.DoesNotContain('\uFFFD', string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void Narration_and_dialogue_never_merge_across_role_or_chapter_boundaries_and_keep_order()
    {
        const string chapterOne = "He said, \"Hi.\" Then.";
        const string chapterTwo = "Later \"Again.\" End.";
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 10, 12)}]")),
            $"[{ConversionTestSupport.Span(1, 7, 12)}]");

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan(
            [new Chapter(0, chapterOne), new Chapter(1, chapterTwo)], analysis, Limit);

        Assert.Equal(
            ["narrator", "1", "narrator", "narrator", "unknown-speaker", "narrator"],
            chunks.Select(chunk => chunk.Role).ToArray());
        Assert.Equal(
            ["He said, \"", "Hi", ".\" Then.", "Later \"", "Again", ".\" End."],
            chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal([0, 1, 2, 3, 4, 5], chunks.Select(chunk => chunk.Index).ToArray());
        Assert.Equal(
            ["chunk-000000", "chunk-000001", "chunk-000002", "chunk-000003", "chunk-000004", "chunk-000005"],
            chunks.Select(chunk => chunk.ChunkId).ToArray());
        Assert.Equal([0, 0, 0, 1, 1, 1], chunks.Select(chunk => chunk.SpineIndex).ToArray());
    }

    [Fact]
    public void Whitespace_only_narration_emits_no_chunk_and_a_zero_length_span_emits_nothing()
    {
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(ConversionTestSupport.Character(
                "1",
                $"[{ConversionTestSupport.Span(0, 3, 5)},{ConversionTestSupport.Span(0, 5, 5)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan("   Hi   ", analysis);

        SynthesisChunk chunk = Assert.Single(chunks);
        Assert.Equal("Hi", chunk.Text);
        Assert.Equal("1", chunk.Role);
    }

    [Fact]
    public void A_punctuation_only_dialogue_span_emits_no_chunk_and_leaves_its_text_to_narration()
    {
        const string text = "He said “Hi.” She left.";
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 12, 13)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis);

        Assert.All(chunks, chunk => Assert.True(
            chunk.Text.Any(char.IsLetterOrDigit),
            $"The chunk '{chunk.Text}' has nothing a provider can speak."));
        Assert.DoesNotContain(chunks, chunk => chunk.Role == "1");
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.Equal([0, 1], chunks.Select(chunk => chunk.Index).ToArray());
    }

    [Fact]
    public void A_merged_character_row_uses_the_surviving_id_and_its_explicit_merge_membership()
    {
        var merged = new CharacterReview(
            "2",
            "Tom",
            3,
            ["Tommy"],
            ["Hi"],
            [new SourceSpan(0, 3, 5)],
            ["2", "5"],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, string>(),
            new Dictionary<string, CastingPreference>());
        AnalysisResult analysis = AnalysisResult.FromJson("""{"characters":[]}""", "inline").WithCharacters([merged]);

        IReadOnlyList<SynthesisChunk> chunks = Plan("   Hi   ", analysis);

        SynthesisChunk chunk = Assert.Single(chunks);
        Assert.Equal("2", chunk.Role);
        Assert.Equal("Hi", chunk.Text);
    }

    [Fact]
    public void Chunk_ids_and_text_hashes_are_stable_and_sequential()
    {
        string text = new('a', Limit + 5);

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Equal(["chunk-000000", "chunk-000001"], chunks.Select(chunk => chunk.ChunkId).ToArray());
        Assert.All(chunks, chunk =>
            Assert.Equal(Hash(chunk.Text), chunk.TextSha256));
        Assert.Matches("^[0-9a-f]{64}$", chunks[0].TextSha256);
        Assert.NotEqual(chunks[0].TextSha256, chunks[1].TextSha256);
    }

    [Fact]
    public void A_span_outside_its_chapter_is_a_typed_chunking_failure()
    {
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 4, 12)}]")));

        ConversionFailedException failure = Assert.Throws<ConversionFailedException>(
            () => Plan("short", analysis));

        Assert.Equal(ConversionStage.Chunking, failure.Stage);
        Assert.Contains("chapter", failure.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Overlapping_spans_are_a_typed_chunking_failure()
    {
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 0, 4)}]")),
            $"[{ConversionTestSupport.Span(0, 3, 6)}]");

        ConversionFailedException failure = Assert.Throws<ConversionFailedException>(
            () => Plan("abcdefgh", analysis));

        Assert.Equal(ConversionStage.Chunking, failure.Stage);
        Assert.Contains("overlap", failure.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_blank_line_between_chunks_outranks_the_sentence_end()
    {
        const string text = "One.\n\nTwo.";
        Assert.Equal([0, 6], CalibreText.ParagraphStarts(text));

        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 0, 4)}]")),
            $"[{ConversionTestSupport.Span(0, 6, 10)}]");
        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis, limit: 4);
        Assert.Equal(2, chunks.Count);
        Assert.Equal("One.", chunks[0].Text);
        Assert.Equal("Two.", chunks[1].Text);
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_sentence_end_without_a_paragraph_break_is_a_sentence_seam()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("One. Two.", limit: 6);

        Assert.Equal("One.", chunks[0].Text);
        Assert.Equal(SeamClass.Sentence, chunks[0].Seam);
    }

    [Fact]
    public void A_sentence_end_inside_closing_quotes_is_a_sentence_seam()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("He said \"Stop!\" Next.", limit: 16);

        Assert.Equal("He said \"Stop!\"", chunks[0].Text);
        Assert.Equal(SeamClass.Sentence, chunks[0].Seam);
    }

    [Fact]
    public void A_comma_or_space_split_is_no_seam()
    {
        IReadOnlyList<SynthesisChunk> comma = Plan("One, Two, Three.", limit: 6);
        IReadOnlyList<SynthesisChunk> space = Plan("One Two Three", limit: 4);

        Assert.Equal("One,", comma[0].Text);
        Assert.Equal(SeamClass.None, comma[0].Seam);
        Assert.Equal("One ", space[0].Text);
        Assert.Equal(SeamClass.None, space[0].Seam);
    }

    [Fact]
    public void The_last_chunk_of_a_chapter_carries_the_chapter_seam()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("One.");

        SynthesisChunk chunk = Assert.Single(chunks);
        Assert.Equal(SeamClass.Chapter, chunk.Seam);
    }

    [Fact]
    public void A_leading_chapter_heading_is_its_own_narrator_chunk_with_the_heading_seam()
    {
        const string title = "Chapter 1: The Arrival";
        var chapter = new Chapter(0, title + "\n\nHe opened the door.", title);

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([chapter], Analysis("[]"), Limit);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(SynthesisChunkPlanner.NarratorRole, chunks[0].Role);
        Assert.Equal(title + "\n\n", chunks[0].Text);
        Assert.Equal(SeamClass.Heading, chunks[0].Seam);
        Assert.Equal("He opened the door.", chunks[1].Text);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_chapter_heading_after_leading_blank_lines_is_still_isolated()
    {
        const string title = "Chapter 2";
        var chapter = new Chapter(0, "\n\n" + title + "\n\nBody.", title);

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([chapter], Analysis("[]"), Limit);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(title + "\n\n", chunks[0].Text);
        Assert.Equal(SeamClass.Heading, chunks[0].Seam);
        Assert.Equal("Body.", chunks[1].Text);
    }

    [Fact]
    public void A_title_that_does_not_match_the_leading_text_leaves_it_to_the_body()
    {
        const string text = "Different title\n\nBody.";
        var chapter = new Chapter(0, text, "Chapter 1");

        SynthesisChunk chunk = Assert.Single(SynthesisChunkPlanner.Plan([chapter], Analysis("[]"), Limit));

        Assert.Equal(text, chunk.Text);
        Assert.Equal(SeamClass.Chapter, chunk.Seam);
    }

    [Fact]
    public void A_standalone_ornament_is_omitted_and_marks_the_preceding_chunk_as_a_scene_break()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("First paragraph.\n\n***\n\nSecond paragraph.");

        Assert.Equal(2, chunks.Count);
        Assert.Equal("First paragraph.", chunks[0].Text);
        Assert.Equal(SeamClass.SceneBreak, chunks[0].Seam);
        Assert.Equal("Second paragraph.", chunks[1].Text);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Theory]
    [InlineData("***")]
    [InlineData("* * *")]
    [InlineData("---")]
    [InlineData("___")]
    [InlineData("===")]
    [InlineData("###")]
    [InlineData("•••")]
    public void Standalone_ornament_lines_are_omitted(string ornament)
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("First.\n\n" + ornament + "\n\nSecond.");

        Assert.Equal(["First.", "Second."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(SeamClass.SceneBreak, chunks[0].Seam);
    }

    [Fact]
    public void An_ornament_before_any_spoken_chunk_or_repeated_is_omitted_without_empty_chunks()
    {
        SynthesisChunk only = Assert.Single(Plan("***\n\nFirst paragraph."));
        Assert.Equal("First paragraph.", only.Text);
        Assert.Equal(SeamClass.Chapter, only.Seam);

        IReadOnlyList<SynthesisChunk> repeated = Plan("First.\n\n***\n\n---\n\n* * *\n\nSecond.");

        Assert.Equal(["First.", "Second."], repeated.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(
            [SeamClass.SceneBreak, SeamClass.Chapter],
            repeated.Select(chunk => chunk.Seam).ToArray());
    }

    [Fact]
    public void An_ornament_at_the_end_never_replaces_the_chapter_seam()
    {
        SynthesisChunk chunk = Assert.Single(Plan("First.\n\n***"));

        Assert.Equal("First.", chunk.Text);
        Assert.Equal(SeamClass.Chapter, chunk.Seam);
    }

    [Fact]
    public void A_heading_before_an_ornament_keeps_the_heading_seam()
    {
        const string title = "Chapter 1";
        var chapter = new Chapter(0, title + "\n\n***\n\nBody.", title);

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([chapter], Analysis("[]"), Limit);

        Assert.Equal(["Chapter 1\n\n", "Body."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(
            [SeamClass.Heading, SeamClass.Chapter],
            chunks.Select(chunk => chunk.Seam).ToArray());
    }

    [Fact]
    public void A_long_multi_paragraph_narrator_run_splits_at_the_paragraph_boundary()
    {
        string first = new string('a', 300) + ".";
        string second = new string('b', 300) + ".";
        string text = first + "\n\n" + second;

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(first + "\n\n", chunks[0].Text);
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal(second, chunks[1].Text);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_multi_paragraph_narrator_run_over_the_limit_splits_at_the_soft_budget_from_the_start()
    {
        string paragraph = new string('a', 249) + ".";
        string text = string.Join("\n\n", Enumerable.Repeat(paragraph, 10));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        string firstTwo = paragraph + "\n\n" + paragraph + "\n\n";
        Assert.Equal(firstTwo, chunks[0].Text);
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.All(chunks, chunk =>
            Assert.True(ConversionTestSupport.ScalarCount(chunk.Text) <= Limit));
    }

    [Fact]
    public void A_short_multi_paragraph_narrator_run_stays_one_chunk()
    {
        const string text = "First.\n\nSecond.";

        SynthesisChunk chunk = Assert.Single(Plan(text));

        Assert.Equal(text, chunk.Text);
        Assert.Equal(SeamClass.Chapter, chunk.Seam);
    }

    [Fact]
    public void An_oversized_heading_puts_the_heading_seam_only_on_its_last_fragment()
    {
        string title = new('H', 25);
        var chapter = new Chapter(0, title + "\n\nBody.", title);

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([chapter], Analysis("[]"), 10);

        string head = new string('H', 10);
        string tail = new string('H', 5) + "\n\n";
        Assert.Equal([head, head, tail, "Body."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(
            [SeamClass.None, SeamClass.None, SeamClass.Heading, SeamClass.Chapter],
            chunks.Select(chunk => chunk.Seam).ToArray());
    }

    [Fact]
    public void The_splitter_skips_abbreviations_decimals_and_initials()
    {
        IReadOnlyList<SynthesisChunk> abbreviation = Plan("Dr. Smith walked home. Later.", limit: 19);
        Assert.Equal("Dr. Smith walked ", abbreviation[0].Text);

        IReadOnlyList<SynthesisChunk> name = Plan("J.R. Smith arrived.", limit: 12);
        Assert.Equal("J.R. Smith ", name[0].Text);

        IReadOnlyList<SynthesisChunk> decimalNumber = Plan("Pi is 3.14 here", limit: 11);
        Assert.Equal("Pi is 3.14 ", decimalNumber[0].Text);
    }

    [Fact]
    public void A_multi_character_sentence_end_stays_with_its_punctuation()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("What?! Next.", limit: 7);

        Assert.Equal("What?!", chunks[0].Text);
        Assert.Equal(SeamClass.Sentence, chunks[0].Seam);
        Assert.Equal(" Next.", chunks[1].Text);
    }

    [Fact]
    public void A_paragraph_break_outranks_a_later_sentence_end()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("One.\n\nTwo.", limit: 7);

        Assert.Equal("One.\n\n", chunks[0].Text);
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal("Two.", chunks[1].Text);
    }

    [Theory]
    [InlineData("One; two", 6, "One;")]
    [InlineData("One: two", 6, "One:")]
    [InlineData("One—two", 6, "One—")]
    public void Clause_boundaries_outrank_whitespace(string text, int limit, string expectedFirst)
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan(text, limit: limit);

        Assert.Equal(expectedFirst, chunks[0].Text);
    }

    [Fact]
    public void A_dense_expanding_percent_chunk_splits_under_the_provider_expanded_limit()
    {
        const int limit = 600;
        string text = string.Concat(Enumerable.Repeat("+15% ", 80));

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan(
            [new Chapter(0, text)],
            Analysis("[]"),
            limit,
            ["omnivoice"],
            PronunciationLexicon.Empty);

        Assert.True(chunks.Count > 1);
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.All(chunks, chunk =>
            Assert.True(
                UnicodeText.ScalarCount(
                    SpeechText.ForProvider(chunk.Text, "omnivoice", PronunciationLexicon.Empty)
                        .AsSpan()) <= limit));
    }

    [Fact]
    public void A_long_lexicon_replacement_splits_under_the_provider_expanded_limit()
    {
        const int limit = 600;
        string text = string.Join(" ", Enumerable.Repeat("token", 100));
        PronunciationLexicon lexicon = Lexicon(
            """[{ "pattern": "token", "replacement": "a_very_long_pronunciation_replacement" }]""");

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan(
            [new Chapter(0, text)],
            Analysis("[]"),
            limit,
            ["omnivoice"],
            lexicon);

        Assert.True(chunks.Count > 1);
        Assert.Equal(text, string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.All(chunks, chunk =>
            Assert.True(
                UnicodeText.ScalarCount(
                    SpeechText.ForProvider(chunk.Text, "omnivoice", lexicon).AsSpan()) <= limit));
    }

    [Fact]
    public void A_mid_sentence_role_change_is_a_role_switch_seam()
    {
        const string text = "\"Hello,\" he said.";
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 1, 7)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis);

        Assert.Equal(["1", "narrator"], chunks.Select(chunk => chunk.Role).ToArray());
        Assert.Equal(["Hello,", "\" he said."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(SeamClass.RoleSwitch, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_sentence_end_outranks_a_role_switch()
    {
        const string text = "\"Hello.\" he said.";
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 1, 7)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis);

        Assert.Equal(["1", "narrator"], chunks.Select(chunk => chunk.Role).ToArray());
        Assert.Equal(SeamClass.Sentence, chunks[0].Seam);
    }

    [Fact]
    public void A_paragraph_break_outranks_a_role_switch()
    {
        const string text = "Aa.\n\nBb.";
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character("1", $"[{ConversionTestSupport.Span(0, 0, 3)}]"),
                ConversionTestSupport.Character("2", $"[{ConversionTestSupport.Span(0, 5, 8)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis);

        Assert.Equal(["1", "2"], chunks.Select(chunk => chunk.Role).ToArray());
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_heading_seam_outranks_a_role_switch()
    {
        const string title = "Chapter 1";
        string text = title + "\n\n\"Hello.\"";
        var chapter = new Chapter(0, text, title);
        int helloStart = text.IndexOf("Hello", StringComparison.Ordinal);
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(
                    "1",
                    $"[{ConversionTestSupport.Span(0, helloStart, helloStart + "Hello".Length)}]")));

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([chapter], analysis, Limit);

        Assert.Equal(["narrator", "1"], chunks.Select(chunk => chunk.Role).ToArray());
        Assert.Equal(SeamClass.Heading, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_scene_break_outranks_a_role_switch()
    {
        const string text = "First.\n\n***\n\n\"Hi.\"";
        int hiStart = text.IndexOf("Hi", StringComparison.Ordinal);
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(
                    "1",
                    $"[{ConversionTestSupport.Span(0, hiStart, hiStart + "Hi".Length)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis);

        Assert.Equal(["narrator", "1"], chunks.Select(chunk => chunk.Role).ToArray());
        Assert.Equal(SeamClass.SceneBreak, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_same_role_mid_sentence_split_stays_no_seam()
    {
        const string text = "\"Hello there friend.\"";
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(
                    "1",
                    $"[{ConversionTestSupport.Span(0, 1, text.Length - 1)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis, limit: 10);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.Equal("1", chunk.Role));
        Assert.All(chunks.Take(chunks.Count - 1), chunk => Assert.Equal(SeamClass.None, chunk.Seam));
    }

    [Fact]
    public void A_dash_divider_line_between_paragraphs_is_omitted_and_marks_a_scene_break()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("Para one.\n\n- - - -\n\nPara two.");

        Assert.Equal(["Para one.", "Para two."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(
            [SeamClass.SceneBreak, SeamClass.Chapter],
            chunks.Select(chunk => chunk.Seam).ToArray());
    }

    [Theory]
    [InlineData("━━━")]
    [InlineData("────")]
    [InlineData("¯¯¯¯¯¯")]
    [InlineData("―――――")]
    [InlineData("⁂")]
    [InlineData("☙")]
    [InlineData("■")]
    [InlineData("✦ ✦ ✦")]
    [InlineData("~ ~ ~")]
    [InlineData("*- -*")]
    [InlineData("*.*")]
    [InlineData("%\u2800%\u2800%%%%")]
    public void Standalone_unicode_dividers_are_omitted_and_mark_a_scene_break(string divider)
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("First.\n\n" + divider + "\n\nSecond.");

        Assert.Equal(["First.", "Second."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(SeamClass.SceneBreak, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_divider_with_an_invisible_suffix_is_still_a_scene_break()
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("Para one.\n\n***\u200b\n\nPara two.");

        Assert.Equal(["Para one.", "Para two."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(SeamClass.SceneBreak, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Theory]
    [InlineData("...")]
    [InlineData("“......”")]
    [InlineData("\"...?\"")]
    [InlineData("…")]
    [InlineData("???")]
    [InlineData("[...]")]
    public void A_standalone_silent_punctuation_line_is_omitted_without_a_scene_break(string silent)
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan("Para one.\n\n" + silent + "\n\nPara two.");

        Assert.Equal(["Para one.", "Para two."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Theory]
    [InlineData("Oh")]
    [InlineData("+0")]
    [InlineData("I")]
    [InlineData("1.")]
    public void Short_speech_lines_are_never_treated_as_dividers(string speech)
    {
        SynthesisChunk chunk = Assert.Single(Plan(speech));

        Assert.Equal(speech, chunk.Text);
        Assert.Equal(SeamClass.Chapter, chunk.Seam);
    }

    [Fact]
    public void A_non_narrator_segment_wrapped_in_dividers_loses_the_dividers_and_marks_scene_breaks()
    {
        const string text = "Intro.\n\n***\nInspection failed.\n***\n\nOutro.";
        int systemStart = text.IndexOf("***", StringComparison.Ordinal);
        int systemEnd = text.IndexOf("***", systemStart + 1, StringComparison.Ordinal) + 3;
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(
                    "system",
                    $"[{ConversionTestSupport.Span(0, systemStart, systemEnd)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis);

        Assert.Equal(
            ["Intro.\n\n", "Inspection failed.", "\n\nOutro."],
            chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(
            ["narrator", "system", "narrator"],
            chunks.Select(chunk => chunk.Role).ToArray());
        Assert.Equal(
            [SeamClass.SceneBreak, SeamClass.SceneBreak, SeamClass.Chapter],
            chunks.Select(chunk => chunk.Seam).ToArray());
        Assert.DoesNotContain("***", string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void A_silent_line_inside_a_dialogue_segment_is_omitted_without_a_scene_break()
    {
        const string text = "Hello.\n\n...\n\nAgain.";
        AnalysisResult analysis = Analysis(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(
                    "1",
                    $"[{ConversionTestSupport.Span(0, 0, text.Length)}]")));

        IReadOnlyList<SynthesisChunk> chunks = Plan(text, analysis);

        Assert.Equal(["Hello.", "Again."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.All(chunks, chunk => Assert.Equal("1", chunk.Role));
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_divider_inside_the_heading_region_is_omitted_and_the_heading_seam_wins()
    {
        const string title = "Chapter 1\n\n***";
        var chapter = new Chapter(0, title + "\n\nBody.", title);

        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([chapter], Analysis("[]"), Limit);

        Assert.Equal(["Chapter 1", "Body."], chunks.Select(chunk => chunk.Text).ToArray());
        Assert.Equal(
            [SeamClass.Heading, SeamClass.Chapter],
            chunks.Select(chunk => chunk.Seam).ToArray());
    }

    [Theory]
    [InlineData("Oh", "Speech")]
    [InlineData("+0", "Speech")]
    [InlineData("I", "Speech")]
    [InlineData("1.", "Speech")]
    [InlineData("+15%", "Speech")]
    [InlineData("“Hello.”", "Speech")]
    [InlineData("***", "SceneBreak")]
    [InlineData("--", "SceneBreak")]
    [InlineData("---", "SceneBreak")]
    [InlineData("- -", "SceneBreak")]
    [InlineData("- - - -", "SceneBreak")]
    [InlineData("\u2013 \u2013", "SceneBreak")]
    [InlineData("\u2014", "SceneBreak")]
    [InlineData("\u2015", "SceneBreak")]
    [InlineData("━━━", "SceneBreak")]
    [InlineData("⁂", "SceneBreak")]
    [InlineData("☙", "SceneBreak")]
    [InlineData("■", "SceneBreak")]
    [InlineData("✦ ✦ ✦", "SceneBreak")]
    [InlineData("~ ~ ~", "SceneBreak")]
    [InlineData("*- -*", "SceneBreak")]
    [InlineData("*.*", "SceneBreak")]
    [InlineData("%\u2800%\u2800%%%%", "SceneBreak")]
    [InlineData("***\u200b", "SceneBreak")]
    [InlineData("", "SilentPunctuation")]
    [InlineData("   ", "SilentPunctuation")]
    [InlineData("\u200b", "SilentPunctuation")]
    [InlineData("\u200c", "SilentPunctuation")]
    [InlineData("...", "SilentPunctuation")]
    [InlineData("“......”", "SilentPunctuation")]
    [InlineData("\"...?\"", "SilentPunctuation")]
    [InlineData("…", "SilentPunctuation")]
    [InlineData("???", "SilentPunctuation")]
    [InlineData("[...]", "SilentPunctuation")]
    [InlineData("!", "SilentPunctuation")]
    [InlineData("?", "SilentPunctuation")]
    [InlineData(".", "SilentPunctuation")]
    [InlineData("\"\"", "SilentPunctuation")]
    [InlineData("-", "SilentPunctuation")]
    [InlineData("-......", "SilentPunctuation")]
    public void DividerClassifier_classifies_each_line_kind(string line, string expected)
    {
        Assert.Equal(Enum.Parse<LineKind>(expected), DividerClassifier.Classify(line));
    }

    private static PronunciationLexicon Lexicon(string json)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory("chunk-planner-lexicon"), "data");
        Directory.CreateDirectory(dataRoot);
        File.WriteAllText(PronunciationLexicon.GlobalPath(dataRoot), json);
        return PronunciationLexicon.Load(dataRoot);
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}
