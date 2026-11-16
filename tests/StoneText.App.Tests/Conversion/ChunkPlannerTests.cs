using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Lossless chunk planning over canned analyses and chapter texts: the 2,000-scalar limit,
/// separator-priority splits that never lose or duplicate a character, speaker and chapter
/// boundaries that never merge, chapter-final chunks carrying the chapter seam, and the refusal
/// of spans that do not fit their chapter.
/// </summary>
public sealed class ChunkPlannerTests
{
    private const int Limit = 2000;

    private static IReadOnlyList<SynthesisChunk> Plan(string chapterText, AnalysisResult? analysis = null) =>
        SynthesisChunkPlanner.Plan(
            [new Chapter(0, "h", chapterText)],
            analysis ?? Analysis("[]"),
            Limit);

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
            [new Chapter(0, "a", chapterOne), new Chapter(1, "b", chapterTwo)], analysis, Limit);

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
            [new SourceSpan(0, "h", 3, 5)],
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
    public void A_source_paragraph_break_between_chunks_outranks_the_sentence_end()
    {
        IReadOnlyList<SynthesisChunk> chunks = PlanWithBreaks("One.Two.", [4], limit: 4);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("One.", chunks[0].Text);
        Assert.Equal("Two.", chunks[1].Text);
        Assert.Equal(SeamClass.Paragraph, chunks[0].Seam);
        Assert.Equal(SeamClass.Chapter, chunks[1].Seam);
    }

    [Fact]
    public void A_sentence_end_without_a_paragraph_break_is_a_sentence_seam()
    {
        IReadOnlyList<SynthesisChunk> chunks = PlanWithBreaks("One. Two.", [], limit: 6);

        Assert.Equal("One.", chunks[0].Text);
        Assert.Equal(SeamClass.Sentence, chunks[0].Seam);
    }

    [Fact]
    public void A_sentence_end_inside_closing_quotes_is_a_sentence_seam()
    {
        IReadOnlyList<SynthesisChunk> chunks = PlanWithBreaks("He said \"Stop!\" Next.", [], limit: 16);

        Assert.Equal("He said \"Stop!\" ", chunks[0].Text);
        Assert.Equal(SeamClass.Sentence, chunks[0].Seam);
    }

    [Fact]
    public void A_comma_or_space_split_is_no_seam()
    {
        IReadOnlyList<SynthesisChunk> comma = PlanWithBreaks("One, Two, Three.", [], limit: 6);
        IReadOnlyList<SynthesisChunk> space = PlanWithBreaks("One Two Three", [], limit: 4);

        Assert.Equal("One,", comma[0].Text);
        Assert.Equal(SeamClass.None, comma[0].Seam);
        Assert.Equal("One ", space[0].Text);
        Assert.Equal(SeamClass.None, space[0].Seam);
    }

    [Fact]
    public void The_last_chunk_of_a_chapter_carries_the_chapter_seam()
    {
        IReadOnlyList<SynthesisChunk> chunks = PlanWithBreaks("One.", [3]);

        SynthesisChunk chunk = Assert.Single(chunks);
        Assert.Equal(SeamClass.Chapter, chunk.Seam);
    }

    private static IReadOnlyList<SynthesisChunk> PlanWithBreaks(
        string chapterText, int[] paragraphBreaks, int limit = Limit) =>
        SynthesisChunkPlanner.Plan(
            [new Chapter(0, "h", chapterText, paragraphBreaks: paragraphBreaks)],
            Analysis("[]"),
            limit);

    private static string Hash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}
