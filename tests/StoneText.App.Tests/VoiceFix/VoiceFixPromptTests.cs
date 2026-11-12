using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixPromptTests
{
    private const string ExpectedPrefix = """
        <task>
        goal: reattribute dialogue speakers
        output: raw json array only [{"i": int passage number, "code": str character id}]
        absent key -> unchanged or narration passage
        example: [20] speaker=20 "Nonsense." -> omit | [34] speaker=24 "They..." -> {"i": 34, "code": "5"}
        </task>
        <roster>
        5 = Anna (aliases: Annie; samples: "Hi." | "Bye.")
        20 = Tom (aliases: Tommy; samples: "Hello," | "Why?" | "Yo.")
        24 = Sylas (aliases: ; samples: "...")
        </roster>
        <rules>
        scope: dialogue passages only
        unknown narrator gaps -> never emit
        name inside quotes -> listener not speaker
        mixed paragraph with dialogue -> speaker from dialogue portion
        reply: raw json array only, no prose no fences
        code -> roster character id digits only
        </rules>
        """;

    private static CharacterReview Row(string id, string display, string[] aliases, string[] samples) =>
        new(id, display, samples.Length, aliases, samples, [], [id],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, CastingPreference>());

    private static IReadOnlyList<CharacterReview> Rows() =>
    [
        Row("5", "Anna", ["Annie"], ["\"Hi.\"", "\"Bye.\""]),
        Row("20", "Tom", ["Tommy"], ["\"Hello,\"", "\"Why?\"", "\"Yo.\"", "\"Extra.\""]),
        Row("24", "Sylas", [], ["\"...\""]),
    ];

    [Fact]
    public void System_prefix_matches_the_pinned_task_roster_rules_shape()
    {
        Assert.Equal(ExpectedPrefix, VoiceFixPrompt.BuildSystemPrefix(Rows()));
    }

    [Fact]
    public void System_prefix_keeps_three_verbatim_samples_and_drops_the_rest()
    {
        string prefix = VoiceFixPrompt.BuildSystemPrefix(Rows());

        Assert.Contains("\"Hello,\" | \"Why?\" | \"Yo.\"", prefix, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Extra.\"", prefix, StringComparison.Ordinal);
    }

    [Fact]
    public void System_prefix_is_byte_identical_across_builds_of_one_run()
    {
        IReadOnlyList<CharacterReview> rows = Rows();

        Assert.Equal(VoiceFixPrompt.BuildSystemPrefix(rows), VoiceFixPrompt.BuildSystemPrefix(rows));
    }

    [Fact]
    public void System_prefix_sends_no_diagnose_only_fields()
    {
        string prefix = VoiceFixPrompt.BuildSystemPrefix(Rows());

        foreach (string forbidden in new[]
        {
            "PronounsByOriginalId", "PassageCount", "WorkerMeasurements", "OriginalIds",
            "CharStart", "unknown_spans", "measurements", "pronouns",
        })
        {
            Assert.DoesNotContain(forbidden, prefix, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void User_block_fuses_adjacent_tag_claims_into_speaker_turns()
    {
        const string text = "Tom said, \"Hello there.\" Anna answered, \"I am fine.\"";
        var chapter = new Chapter(0, "Text/ch01.xhtml", text, "Arrival");
        AnalysisResult analysis = AnalysisFor(0, text,
        [
            ("3", "Tom", [SpanOf(text, "\"Hello there.\"")]),
            ("12", "Anna", [SpanOf(text, "\"I am fine.\"")]),
        ]);

        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);

        Assert.Equal("Sample Book, Chapter 1. Arrival", block.ContextLine);
        Assert.Equal(
            "Sample Book, Chapter 1. Arrival\n"
            + "[0] speaker=3 Tom said, \"Hello there.\"\n"
            + "[1] speaker=12 Anna answered, \"I am fine.\"",
            block.Text);
        Assert.Equal(
            ["3", "12"],
            block.Passages.Select(passage => passage.SpeakerLabel).ToArray());
    }

    [Fact]
    public void User_block_fuses_a_single_speaker_turn_and_cuts_at_a_competing_claim()
    {
        const string text = "Mary smiled. \"Welcome back,\" she said. \"We missed you.\" John waved.";
        var chapter = new Chapter(0, "Text/ch01.xhtml", text, "Arrival");
        AnalysisResult analysis = AnalysisFor(0, text,
        [
            ("3", "Mary", [SpanOf(text, "\"Welcome back,\""), SpanOf(text, "\"We missed you.\"")]),
            ("12", "John", []),
        ]);

        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);

        // Mary's beat, both quotes, and her tag fuse into one turn anchored to a dialogue span;
        // John's action names a competing speaker and stays a narrator gap.
        Assert.Equal(
            ["3", "narrator"],
            block.Passages.Select(passage => passage.SpeakerLabel).ToArray());
        Assert.StartsWith("Mary smiled.", block.Passages[0].Text, StringComparison.Ordinal);
        Assert.Equal(
            SpanOf(text, "\"We missed you.\""),
            (block.Passages[0].Span!.CharStart, block.Passages[0].Span!.CharEnd));
    }

    [Fact]
    public void User_block_omits_an_absent_chapter_title()
    {
        const string text = "Tom said, \"Hello there.\" Anna answered, \"I am fine.\"";
        var chapter = new Chapter(0, "Text/ch01.xhtml", text);
        AnalysisResult analysis = AnalysisFor(0, text,
        [
            ("3", "Tom", [SpanOf(text, "\"Hello there.\"")]),
            ("12", "Anna", [SpanOf(text, "\"I am fine.\"")]),
        ]);

        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);

        Assert.Equal("Sample Book, Chapter 1.", block.ContextLine);
        Assert.StartsWith("Sample Book, Chapter 1.\n[0] ", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void User_block_marks_unknown_spans_unknown()
    {
        const string text = "Tom said, \"Hello there.\" Anna answered, \"I am fine.\"";
        var chapter = new Chapter(0, "Text/ch01.xhtml", text, "Arrival");
        AnalysisResult analysis = AnalysisFor(0, text,
            [("3", "Tom", [SpanOf(text, "\"Hello there.\"")])],
            [SpanOf(text, "\"I am fine.\"")]);

        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Sample Book", chapter, analysis);

        Assert.Contains("[2] speaker=unknown \"I am fine.\"", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void User_block_collapses_whitespace_runs_and_keeps_punctuation()
    {
        const string text = "\"Listen,\"  he   whispered.\n\t\"Go!\"";
        var chapter = new Chapter(1, "Text/ch02.xhtml", text);
        AnalysisResult analysis = AnalysisFor(1, text,
        [
            ("7", "Tom", [SpanOf(text, "\"Listen,\"")]),
            ("12", "Anna", [SpanOf(text, "\"Go!\"")]),
        ]);

        VoiceFixUserBlock block = VoiceFixPrompt.BuildUserBlock("Book", chapter, analysis);

        Assert.Equal(
            "Book, Chapter 2.\n"
            + "[0] speaker=7 \"Listen,\" he whispered.\n"
            + "[1] speaker=12 \"Go!\"",
            block.Text);
    }

    private static (int Start, int End) SpanOf(string text, string slice)
    {
        int start = text.IndexOf(slice, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Test setup is wrong: {slice} is not in the chapter text.");
        return (start, start + slice.Length);
    }

    private static AnalysisResult AnalysisFor(
        int spineIndex,
        string text,
        (string Id, string Display, (int Start, int End)[] Spans)[] characters,
        (int Start, int End)[]? unknown = null)
    {
        var payload = new
        {
            characters = characters.Select(character => new
            {
                character_id = character.Id,
                display_name = character.Display,
                passage_count = character.Spans.Length,
                aliases = Array.Empty<string>(),
                samples = Array.Empty<string>(),
                spans = character.Spans.Select(span => new
                {
                    spine_index = spineIndex,
                    source_href = "Text/ch01.xhtml",
                    char_start = span.Start,
                    char_end = span.End,
                }).ToArray(),
                pronouns = new Dictionary<string, int>(),
            }).ToArray(),
            unknown_spans = (unknown ?? []).Select(span => new
            {
                spine_index = spineIndex,
                source_href = "Text/ch01.xhtml",
                char_start = span.Start,
                char_end = span.End,
            }).ToArray(),
        };
        _ = text;
        return AnalysisResult.FromJson(
            System.Text.Json.JsonSerializer.Serialize(payload), "voice-fix-test");
    }
}
