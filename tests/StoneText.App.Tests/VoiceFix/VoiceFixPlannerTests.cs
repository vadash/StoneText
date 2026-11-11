using System.Globalization;
using System.Text;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixPlannerTests
{
    [Fact]
    public void Plan_orders_blocks_by_spine_and_source_and_skips_a_chapter_with_no_dialogue()
    {
        const string first = "Opening narration. \"Hello A.\"";
        const string silent = "Only narration lives here, with no dialogue at all.";
        const string last = "Later narration. \"Hello C.\"";
        Chapter chapter0 = new(0, "h0", first, "One");
        Chapter chapter1 = new(1, "h1", silent, "Two");
        Chapter chapter2 = new(2, "h2", last, "Three");
        AnalysisResult analysis = Analysis(
            (0, "A", SpanOf(first, "\"Hello A.\"")),
            (2, "C", SpanOf(last, "\"Hello C.\"")));

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter0, chapter1, chapter2], analysis);

        Assert.Equal([0, 2], blocks.Select(block => block.Chapter.SpineIndex).ToArray());
        Assert.All(blocks, block => Assert.Equal(0, block.ChapterBlockIndex));
        Assert.Equal("chapter 1 block 0", blocks[0].Name);
        Assert.Equal("chapter 3 block 0", blocks[1].Name);
        Assert.Contains("[1] speaker=A \"Hello A.\"", blocks[0].UserBlock.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Only narration", blocks[1].UserBlock.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void First_block_starts_at_the_chapter_first_segment_so_opening_narration_leads()
    {
        const string text = "Opening narration. \"Hello A.\"";
        Chapter chapter = new(0, "h0", text, "One");
        AnalysisResult analysis = Analysis((0, "A", SpanOf(text, "\"Hello A.\"")));

        VoiceFixPlannedBlock block = Assert.Single(
            VoiceFixPlanner.Plan("Book", [chapter], analysis));

        Assert.True(block.UserBlock.Passages[0].IsNarrator);
        Assert.Equal("Opening narration.", block.UserBlock.Passages[0].Text);
        Assert.Equal(0, block.Start);
        Assert.Equal(1, block.UserBlock.Passages[1].Index);
    }

    [Fact]
    public void A_narrator_cut_ends_the_block_before_the_narrator_passage_closest_to_the_target()
    {
        const string opening = "The scene opens with a short establishing line. ";
        string speech = Quote('a', 6000);
        const string seam = "End of the scene. A new scene opens here.";
        string reply = Quote('b', 6000);
        string text = opening + speech + seam + reply;
        int seamStart = text.IndexOf(seam, StringComparison.Ordinal);
        Chapter chapter = new(0, "h0", text, "One");
        AnalysisResult analysis = Analysis(
            (0, "A", SpanOf(text, speech)),
            (0, "B", SpanOf(text, reply)));

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(seamStart, blocks[0].End);
        Assert.Equal(seamStart, blocks[1].Start);
        Assert.True(blocks[1].UserBlock.Passages[0].IsNarrator);
        Assert.Equal(seam, blocks[1].UserBlock.Passages[0].Text);
        Assert.True(blocks[0].CharacterCount <= VoiceFixPlanner.CapCharacters);
    }

    [Fact]
    public void A_narrator_cut_is_the_substantial_two_sentence_passage_with_no_length()
    {
        const string opening = "Opening. ";
        string speech = Quote('a', 6000);
        const string seam = "One. Two.";
        string reply = Quote('b', 6000);
        string text = opening + speech + seam + reply;
        int seamStart = text.IndexOf(seam, StringComparison.Ordinal);
        Chapter chapter = new(0, "h0", text, "One");
        AnalysisResult analysis = Analysis(
            (0, "A", SpanOf(text, speech)),
            (0, "B", SpanOf(text, reply)));

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis);

        Assert.Equal(seamStart, blocks[0].End);
    }

    [Fact]
    public void A_paragraph_break_is_the_fallback_when_no_narrator_cut_fits()
    {
        var text = new StringBuilder();
        var breaks = new List<int>();
        var spans = new List<(int Spine, string Id, int Start, int End)>();
        text.Append("Opening line. ");
        for (char marker = 'a'; marker <= 'h'; marker++)
        {
            int speechStart = text.Length;
            text.Append(Quote(marker, 1800));
            spans.Add((0, marker.ToString(), speechStart, text.Length));

            int gapStart = text.Length;
            text.Append(new string('g', 119)).Append('.');
            breaks.Add(gapStart + 60);
        }

        string body = text.ToString();
        Chapter chapter = new(0, "h0", body, "One", breaks);
        AnalysisResult analysis = Analysis(spans.ToArray());

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis);

        Assert.True(blocks.Count > 1);
        Assert.Equal(blocks[0].End, blocks[1].Start);
        Assert.Contains(blocks[1].Start, breaks);
        Assert.True(blocks[0].CharacterCount <= VoiceFixPlanner.CapCharacters);
        Assert.True(blocks[0].UserBlock.Passages[^1].IsNarrator);
    }

    [Fact]
    public void A_segment_boundary_cut_is_the_last_resort_and_warns()
    {
        var text = new StringBuilder();
        var spans = new List<(int Spine, string Id, int Start, int End)>();
        for (char marker = 'a'; marker <= 'f'; marker++)
        {
            int start = text.Length;
            text.Append(Quote(marker, 3000));
            spans.Add((0, marker.ToString(), start, text.Length));
        }

        string body = text.ToString();
        Chapter chapter = new(0, "h0", body, "One");
        AnalysisResult analysis = Analysis(spans.ToArray());
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis, warnings.Add);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(spans[2].End, blocks[0].End);
        Assert.Equal(blocks[0].End, blocks[1].Start);
        Assert.True(blocks[0].CharacterCount <= VoiceFixPlanner.CapCharacters);
        Assert.Contains(warnings, warning => warning.Contains("segment boundary", StringComparison.Ordinal));
    }

    [Fact]
    public void A_paragraph_break_inside_a_bare_speech_tag_is_never_chosen()
    {
        var text = new StringBuilder();
        var breaks = new List<int>();
        var spans = new List<(int Spine, string Id, int Start, int End)>();
        text.Append("Opening line. ");
        int quotes = 0;
        int legalBreak = 0;
        foreach (char marker in "abcdefghij")
        {
            int speechStart = text.Length;
            text.Append(Quote(marker, 1400));
            spans.Add((0, marker.ToString(), speechStart, text.Length));
            quotes++;

            if (quotes == 4)
            {
                int gapStart = text.Length;
                text.Append(new string('n', 59)).Append('.');
                legalBreak = gapStart + 30;
                breaks.Add(legalBreak);
            }
            else
            {
                int tagStart = text.Length;
                text.Append(" he said, ");
                breaks.Add(tagStart + 4);
            }
        }

        string body = text.ToString();
        Chapter chapter = new(0, "h0", body, "One", breaks);
        AnalysisResult analysis = Analysis(spans.ToArray());

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis);

        Assert.True(blocks.Count > 1);
        Assert.Equal(legalBreak, blocks[1].Start);
        Assert.DoesNotContain(
            breaks.Where(offset => offset != legalBreak),
            offset => blocks.Any(block => block.Start == offset));
    }

    [Fact]
    public void A_block_after_the_first_carries_three_trailing_segments_as_read_only_overlap()
    {
        var text = new StringBuilder();
        var spans = new List<(int Spine, string Id, int Start, int End)>();
        for (char marker = 'a'; marker <= 'f'; marker++)
        {
            int start = text.Length;
            text.Append(Quote(marker, 3000));
            spans.Add((0, marker.ToString(), start, text.Length));
        }

        string body = text.ToString();
        Chapter chapter = new(0, "h0", body, "One");
        AnalysisResult analysis = Analysis(spans.ToArray());

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis);

        Assert.Equal(3, blocks[1].UserBlock.Overlap.Count);
        Assert.Equal([-3, -2, -1], blocks[1].UserBlock.Overlap.Select(passage => passage.Index).ToArray());
        Assert.Equal(
            ["a", "b", "c"],
            blocks[1].UserBlock.Overlap.Select(passage => passage.SpeakerLabel).ToArray());
        Assert.Equal([0, 1, 2], blocks[1].UserBlock.Passages.Select(passage => passage.Index).ToArray());
        int overlapIndex = blocks[1].UserBlock.Text.IndexOf("[-3]", StringComparison.Ordinal);
        int firstOwnIndex = blocks[1].UserBlock.Text.IndexOf("[0]", StringComparison.Ordinal);
        Assert.True(overlapIndex >= 0 && overlapIndex < firstOwnIndex);
        Assert.True(blocks[1].UserBlock.Text.Length > blocks[1].CharacterCount);
        Assert.Empty(blocks[0].UserBlock.Overlap);
    }

    [Fact]
    public void A_correction_addressing_overlap_context_is_dropped()
    {
        var text = new StringBuilder();
        var spans = new List<(int Spine, string Id, int Start, int End)>();
        for (char marker = 'a'; marker <= 'f'; marker++)
        {
            int start = text.Length;
            text.Append(Quote(marker, 3000));
            spans.Add((0, marker.ToString(), start, text.Length));
        }

        string body = text.ToString();
        Chapter chapter = new(0, "h0", body, "One");
        AnalysisResult analysis = Analysis(spans.ToArray());
        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis);
        var log = new List<string>();

        VoiceFixValidation validation = VoiceFixReply.Validate(
            """[{"i": -1, "code": "a"}]""",
            null,
            blocks[1].UserBlock.Passages,
            new HashSet<string>(["a"]),
            blocks[1].Name,
            log.Add);

        Assert.Empty(validation.Corrections);
        Assert.False(validation.IsDegenerate);
        Assert.Contains(log, line => line.Contains("negative index", StringComparison.Ordinal));
    }

    [Fact]
    public void A_block_over_the_passage_diagnostic_warns_and_is_not_split()
    {
        var text = new StringBuilder();
        var spans = new List<(int Spine, string Id, int Start, int End)>();
        for (int index = 0; index < 30; index++)
        {
            int start = text.Length;
            text.Append('"').Append('q').Append(index).Append(new string('q', 92)).Append('"');
            spans.Add((0, "a", start, text.Length));
        }

        string body = text.ToString();
        Chapter chapter = new(0, "h0", body, "One");
        AnalysisResult analysis = Analysis(spans.ToArray());
        var warnings = new List<string>();

        IReadOnlyList<VoiceFixPlannedBlock> blocks = VoiceFixPlanner.Plan(
            "Book", [chapter], analysis, warnings.Add);

        VoiceFixPlannedBlock block = Assert.Single(blocks);
        Assert.Equal(30, block.UserBlock.Passages.Count);
        Assert.Contains(
            warnings,
            warning => warning.Contains("30 passages", StringComparison.Ordinal)
                && warning.Contains("not split", StringComparison.Ordinal));
    }

    [Fact]
    public void Cancel_keeps_validated_blocks_and_resume_continues_at_the_first_unvalidated_block()
    {
        VoiceFixDraft draft = ThreeBlockDraft();

        draft.Record(0, [new(0, "b")]);
        VoiceFixProgress cancelled = draft.Progress(VoiceFixPassPhase.NotRun);

        Assert.Equal("Not run", cancelled.RailText);
        Assert.Equal(1, draft.ResumeBlockIndex);
        Assert.Equal(1, draft.Corrections);
        Assert.Single(draft.ValidatedBlocks);

        draft.Record(1, [new(0, "b"), new(2, "c")]);
        VoiceFixProgress running = draft.Progress(VoiceFixPassPhase.Running, "primary");

        Assert.Equal(2, draft.ResumeBlockIndex);
        Assert.Equal(3, draft.Corrections);
        Assert.Equal("Block 3 of 3", running.RailText);
        Assert.Contains("Block 3 of 3", running.PaneText, StringComparison.Ordinal);
        Assert.Contains("3 corrections", running.PaneText, StringComparison.Ordinal);
        Assert.Contains("primary", running.PaneText, StringComparison.Ordinal);

        draft.Record(2, []);
        Assert.True(draft.IsComplete);
        Assert.Equal(-1, draft.ResumeBlockIndex);
        Assert.Equal("Corrected (3)", draft.Progress(VoiceFixPassPhase.Corrected, "primary").RailText);
    }

    [Fact]
    public void Apply_uses_only_validated_blocks_and_never_settles_a_cancelled_pass()
    {
        string first = Quote('a', 7000);
        string second = Quote('b', 7000);
        string text = first + second;
        Chapter chapter = new(0, "h0", text, "One");
        AnalysisResult analysis = Analysis(
            (0, "a", SpanOf(text, first)),
            (0, "b", SpanOf(text, second)));
        VoiceFixDraft draft = new(VoiceFixPlanner.Plan("Book", [chapter], analysis));

        draft.Record(0, [new(0, "b")]);
        AnalysisResult corrected = draft.Apply(analysis);

        CharacterReview target = corrected.Characters.Single(row => row.CharacterId == "b");
        Assert.Equal(2, target.Spans.Count);
        Assert.Contains(target.Spans, span => span.CharStart == SpanOf(text, first).Start);
        Assert.Contains(target.Spans, span => span.CharStart == SpanOf(text, second).Start);
        CharacterReview unchanged = corrected.Characters.Single(row => row.CharacterId == "a");
        Assert.Empty(unchanged.Spans);
    }

    [Fact]
    public void The_rail_names_skip_and_a_named_error()
    {
        VoiceFixDraft draft = ThreeBlockDraft();

        Assert.Equal("Skipped", draft.Progress(VoiceFixPassPhase.Skipped).RailText);
        Assert.Equal(
            "billing rejected",
            draft.Progress(VoiceFixPassPhase.Failed, "primary", "billing rejected").RailText);
        Assert.Equal("", draft.Progress(VoiceFixPassPhase.NotRun).PaneText);
    }

    private static VoiceFixDraft ThreeBlockDraft()
    {
        var text = new StringBuilder();
        var spans = new List<(int Spine, string Id, int Start, int End)>();
        for (char marker = 'a'; marker <= 'i'; marker++)
        {
            int start = text.Length;
            text.Append(Quote(marker, 3000));
            spans.Add((0, marker.ToString(), start, text.Length));
        }

        Chapter chapter = new(0, "h0", text.ToString(), "One");
        return new VoiceFixDraft(VoiceFixPlanner.Plan("Book", [chapter], Analysis(spans.ToArray())));
    }

    private static string Quote(char marker, int length) =>
        "\"" + marker.ToString(CultureInfo.InvariantCulture)
        + new string(marker, length - 2) + "\"";

    private static (int Start, int End) SpanOf(string text, string slice)
    {
        int start = text.IndexOf(slice, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Test setup is wrong: {slice} is not in the chapter text.");
        return (start, start + slice.Length);
    }

    private static AnalysisResult Analysis(
        params (int Spine, string Id, (int Start, int End) Span)[] spans) =>
        Analysis(spans.Select(span => (span.Spine, span.Id, span.Span.Start, span.Span.End)).ToArray());

    private static AnalysisResult Analysis(params (int Spine, string Id, int Start, int End)[] spans) =>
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
                            spine_index = span.Spine,
                            source_href = $"h{span.Spine}",
                            char_start = span.Start,
                            char_end = span.End,
                        },
                    },
                    pronouns = new Dictionary<string, int>(),
                }).ToArray(),
                unknown_spans = Array.Empty<object>(),
            }),
            "voice-fix-planner-test");
}
