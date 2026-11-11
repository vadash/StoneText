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

    private static StoneText.App.BookProcessing.Chapter Chapter() =>
        new(0, "h", new string('x', 70), "T");

    private static VoiceFixUserBlock Block(AnalysisResult analysis)
    {
        List<VoiceFixPassage> passages =
        [
            new(0, "3", false),
            new(1, "3", false),
            new(2, "12", false),
            new(3, null, false),
        ];
        return new VoiceFixUserBlock("c", "t", passages);
    }
}
