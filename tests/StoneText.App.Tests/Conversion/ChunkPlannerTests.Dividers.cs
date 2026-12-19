using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Text;
using Xunit;

namespace StoneText.App.Tests.Conversion;

public sealed partial class ChunkPlannerTests
{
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
}
