using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixApplyTests
{
    private const string Source = "voice-fix-apply";

    private static AnalysisResult Analysis() =>
        AnalysisResult.FromJson(
            JsonSerializer.Serialize(new
            {
                characters = new[]
                {
                    new
                    {
                        character_id = "3",
                        display_name = "Tom",
                        passage_count = 2,
                        aliases = (string[])["Tommy"],
                        samples = Array.Empty<string>(),
                        spans = new[]
                        {
                            new { spine_index = 0, source_href = "h", char_start = 0, char_end = 5 },
                            new { spine_index = 0, source_href = "h", char_start = 20, char_end = 25 },
                        },
                        pronouns = new Dictionary<string, int>(),
                    },
                    new
                    {
                        character_id = "12",
                        display_name = "Anna",
                        passage_count = 1,
                        aliases = Array.Empty<string>(),
                        samples = Array.Empty<string>(),
                        spans = new[]
                        {
                            new { spine_index = 0, source_href = "h", char_start = 40, char_end = 45 },
                        },
                        pronouns = new Dictionary<string, int>(),
                    },
                },
                unknown_spans = new[]
                {
                    new { spine_index = 0, source_href = "h", char_start = 60, char_end = 65 },
                },
            }),
            Source);

    [Fact]
    public void Corrected_spans_move_into_target_rows_and_unknowns_leave_the_unknown_list()
    {
        AnalysisResult analysis = Analysis();
        VoiceFixUserBlock block = Block(analysis);

        AnalysisResult after = VoiceFixApplier.Apply(
            analysis,
            [new VoiceFixAppliedBlock(Chapter(), block, [new(1, "12"), new(3, "3")])]);

        CharacterReview tom = after.Characters.Single(row => row.CharacterId == "3");
        CharacterReview anna = after.Characters.Single(row => row.CharacterId == "12");
        Assert.Equal(2, tom.Spans.Count);
        Assert.Equal(2, anna.Spans.Count);
        Assert.Equal(tom.Spans.Count, tom.PassageCount);
        Assert.Equal(anna.Spans.Count, anna.PassageCount);
        Assert.Equal(["3"], tom.OriginalIds);
        Assert.Equal(["Tommy"], tom.Aliases);
        Assert.Contains(new SourceSpan(0, "h", 60, 65), tom.Spans);
        Assert.Contains(new SourceSpan(0, "h", 20, 25), anna.Spans);
    }

    [Fact]
    public void Negative_index_is_dropped_without_touching_the_result()
    {
        AnalysisResult analysis = Analysis();

        AnalysisResult after = VoiceFixApplier.Apply(
            analysis,
            [new VoiceFixAppliedBlock(Chapter(), Block(analysis), [new(-1, "12")])]);

        Assert.Same(analysis, after);
    }

    [Fact]
    public void Later_duplicate_index_wins()
    {
        AnalysisResult analysis = Analysis();

        AnalysisResult after = VoiceFixApplier.Apply(
            analysis,
            [new VoiceFixAppliedBlock(Chapter(), Block(analysis), [new(0, "12"), new(0, "3")])]);

        Assert.Same(analysis, after);
    }

    [Fact]
    public void Quote_only_unspeakable_span_does_not_shift_the_later_correction()
    {
        const string text = "\"Hi.\" \"\" \"Yo.\"";
        var chapter = new StoneText.App.BookProcessing.Chapter(0, "h", text, "T");
        AnalysisResult analysis = SpanAnalysis(("3", 0, 5), ("24", 6, 8), ("12", 9, 14));
        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Book", chapter, analysis);

        Assert.Equal(["3", "12"], block.Passages.Select(passage => passage.SpeakerLabel).ToArray());

        AnalysisResult after = VoiceFixApplier.Apply(
            analysis,
            [new VoiceFixAppliedBlock(chapter, block, [new(1, "3")])]);

        Assert.Contains(
            new SourceSpan(0, "h", 9, 14),
            after.Characters.Single(row => row.CharacterId == "3").Spans);
        Assert.Contains(
            new SourceSpan(0, "h", 6, 8),
            after.Characters.Single(row => row.CharacterId == "24").Spans);
        Assert.Empty(after.Characters.Single(row => row.CharacterId == "12").Spans);
    }

    private static AnalysisResult SpanAnalysis(params (string Id, int Start, int End)[] spans) =>
        AnalysisResult.FromJson(
            JsonSerializer.Serialize(new
            {
                characters = spans.Select(span => new
                {
                    character_id = span.Id,
                    display_name = span.Id,
                    passage_count = 1,
                    aliases = Array.Empty<string>(),
                    samples = Array.Empty<string>(),
                    spans = new[]
                    {
                        new
                        {
                            spine_index = 0,
                            source_href = "h",
                            char_start = span.Start,
                            char_end = span.End,
                        },
                    },
                    pronouns = new Dictionary<string, int>(),
                }).ToArray(),
                unknown_spans = Array.Empty<object>(),
            }),
            Source);

    private static StoneText.App.BookProcessing.Chapter Chapter() =>
        new(0, "h", new string('x', 70), "T");

    private static VoiceFixUserBlock Block(AnalysisResult analysis)
    {
        List<VoiceFixPassage> passages =
        [
            new(0, "3", false, new SourceSpan(0, "h", 0, 5)),
            new(1, "3", false, new SourceSpan(0, "h", 20, 25)),
            new(2, "12", false, new SourceSpan(0, "h", 40, 45)),
            new(3, null, false, new SourceSpan(0, "h", 60, 65)),
        ];
        return new VoiceFixUserBlock("c", "t", passages);
    }
}
