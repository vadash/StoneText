using StoneText.App.VoiceFix;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixReplyTests
{
    private static readonly HashSet<string> Roster = ["5", "12", "20", "24"];

    private static List<VoiceFixPassage> Passages() =>
    [
        new VoiceFixPassage(0, "5", false),
        new VoiceFixPassage(1, null, true),
        new VoiceFixPassage(2, null, false),
    ];

    private static List<VoiceFixPassage> WorkedExamplePassages()
    {
        var passages = new List<VoiceFixPassage>(35);
        for (int index = 0; index < 35; index++)
        {
            string? speaker = index switch
            {
                20 => "20",
                34 => "24",
                _ => "5",
            };
            passages.Add(new VoiceFixPassage(index, speaker, false));
        }
        return passages;
    }

    private static VoiceFixValidation Validate(
        string reply,
        IReadOnlyList<VoiceFixPassage>? passages = null,
        string? finishReason = null,
        List<string>? log = null)
    {
        log ??= [];
        return VoiceFixReply.Validate(
            reply, finishReason, passages ?? Passages(), Roster, "chapter 1", log.Add);
    }

    [Fact]
    public void Worked_example_omits_unchanged_and_keeps_the_correction()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate(
            """[{"i": 20, "code": "20"}, {"i": 34, "code": "5"}]""",
            WorkedExamplePassages(),
            log: log);

        Assert.False(validation.IsDegenerate);
        Assert.Equal([new VoiceFixCorrection(34, "5")], validation.Corrections);
        Assert.Single(log);
        Assert.Equal(
            "voice-fix block 'chapter 1': drop i=20 class=no-op reason=same speaker as current",
            log[0]);
    }

    [Fact]
    public void Kept_item_needs_exact_keys_a_range_index_and_a_different_roster_code()
    {
        VoiceFixValidation validation = Validate("""[{"i": 0, "code": "12"}]""");

        Assert.False(validation.IsDegenerate);
        Assert.Equal([new VoiceFixCorrection(0, "12")], validation.Corrections);
    }

    [Fact]
    public void Unknown_speaker_may_be_assigned_a_roster_id()
    {
        VoiceFixValidation validation = Validate("""[{"i": 2, "code": "5"}]""");

        Assert.False(validation.IsDegenerate);
        Assert.Equal([new VoiceFixCorrection(2, "5")], validation.Corrections);
    }

    [Fact]
    public void Same_speaker_is_a_no_op_drop()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate("""[{"i": 0, "code": "5"}]""", log: log);

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal(
            ["voice-fix block 'chapter 1': drop i=0 class=no-op reason=same speaker as current"],
            log);
    }

    [Fact]
    public void Digit_string_outside_the_roster_is_a_no_op_drop()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate("""[{"i": 0, "code": "99"}]""", log: log);

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal(
            ["voice-fix block 'chapter 1': drop i=0 class=no-op reason=code outside roster"],
            log);
    }

    [Fact]
    public void Negative_index_is_a_no_op_drop()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate("""[{"i": -1, "code": "5"}]""", log: log);

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal(
            ["voice-fix block 'chapter 1': drop i=-1 class=no-op reason=negative index"],
            log);
    }

    [Fact]
    public void Narrator_index_is_a_narrator_drop()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate("""[{"i": 1, "code": "12"}]""", log: log);

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal(
            ["voice-fix block 'chapter 1': drop i=1 class=narrator reason=addresses narrator segment"],
            log);
    }

    [Theory]
    [InlineData("""[{"i": 0}]""")]
    [InlineData("""[{"i": 0, "code": "5", "why": "x"}]""")]
    [InlineData("""[{"i": "0", "code": "5"}]""")]
    [InlineData("""[{"i": 0.5, "code": "5"}]""")]
    [InlineData("""[{"i": true, "code": "5"}]""")]
    [InlineData("""[{"i": 3, "code": "5"}]""")]
    [InlineData("""[{"i": 0, "code": 5}]""")]
    [InlineData("""[{"i": 0, "code": null}]""")]
    [InlineData("""[{"i": 0, "code": "Tom"}]""")]
    [InlineData("""[{"i": 0, "code": ""}]""")]
    [InlineData("""[{"i": 0, "code": " 5"}]""")]
    [InlineData("""[{"i": 0, "code": "5 "}]""")]
    [InlineData("""[{"i": 1.0, "code": "5"}]""")]
    [InlineData("""[{"i": 0, "code": "12", "i": 2}]""")]
    [InlineData("""[42]""")]
    [InlineData("""["x"]""")]
    public void Malformed_items_are_invalid_drops(string reply)
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate(reply, log: log);

        Assert.True(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Single(log);
        Assert.Contains("class=invalid", log[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_item_beside_a_kept_item_drops_without_failing_the_block()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate(
            """[{"i": 0, "code": "Tom"}, {"i": 0, "code": "12"}]""", log: log);

        Assert.False(validation.IsDegenerate);
        Assert.Equal([new VoiceFixCorrection(0, "12")], validation.Corrections);
        Assert.Single(log);
    }

    [Fact]
    public void Later_duplicate_index_wins()
    {
        VoiceFixValidation validation = Validate(
            """[{"i": 0, "code": "12"}, {"i": 0, "code": "20"}]""");

        Assert.False(validation.IsDegenerate);
        Assert.Equal([new VoiceFixCorrection(0, "20")], validation.Corrections);
    }

    [Fact]
    public void Items_apply_in_reply_order()
    {
        VoiceFixValidation validation = Validate(
            """[{"i": 2, "code": "5"}, {"i": 0, "code": "12"}]""");

        Assert.Equal(
            [new VoiceFixCorrection(2, "5"), new VoiceFixCorrection(0, "12")],
            validation.Corrections);
    }

    [Fact]
    public void Dict_envelope_with_corrections_is_accepted()
    {
        VoiceFixValidation validation = Validate("""{"corrections": [{"i": 0, "code": "12"}]}""");

        Assert.False(validation.IsDegenerate);
        Assert.Equal([new VoiceFixCorrection(0, "12")], validation.Corrections);
    }

    [Fact]
    public void Empty_array_is_valid_with_zero_corrections()
    {
        VoiceFixValidation validation = Validate("[]");

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
    }

    [Fact]
    public void No_op_only_reply_is_valid_with_zero_corrections()
    {
        VoiceFixValidation validation = Validate("""[{"i": 0, "code": "5"}]""");

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
    }

    [Fact]
    public void Mixed_no_op_and_invalid_drops_with_zero_kept_is_valid()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate(
            """[{"i": 0, "code": "5"}, {"i": 0, "code": "Tom"}]""", log: log);

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal(
            [
                "voice-fix block 'chapter 1': drop i=0 class=no-op reason=same speaker as current",
                "voice-fix block 'chapter 1': drop i=0 class=invalid reason=code is not a digit string",
            ],
            log);
    }

    [Theory]
    [InlineData("All good, no changes needed.")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("see [draft] notes")]
    [InlineData("[unclosed")]
    public void Replies_without_a_parseable_array_are_degenerate(string reply)
    {
        VoiceFixValidation validation = Validate(reply);

        Assert.True(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
    }

    [Fact]
    public void Truncated_finish_is_degenerate_even_with_a_parseable_array()
    {
        VoiceFixValidation validation = Validate(
            """[{"i": 0, "code": "12"}]""", finishReason: "length");

        Assert.True(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
    }

    [Theory]
    [InlineData("length", "finish:length truncation")]
    [InlineData("max_tokens", "stop:max_tokens truncation")]
    public void Truncation_is_degenerate_and_the_log_names_the_reason(string finishReason, string reason)
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate(
            """[{"i": 0, "code": "12"}]""", finishReason: finishReason, log: log);

        Assert.True(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal([$"voice-fix block 'chapter 1': degenerate reason={reason}"], log);
    }

    [Theory]
    [InlineData("""[{"i": 0, "code": "12"}]""")]
    [InlineData("""{"corrections": [{"i": 0, "code": "12"}]}""")]
    [InlineData("""Here are the fixes: [{"i": 0, "code": "12"}]""")]
    [InlineData("""Here are the fixes: {"corrections": [{"i": 0, "code": "12"}]}""")]
    public void Both_reply_shapes_are_accepted_and_prose_around_them_is_tolerated(string reply)
    {
        VoiceFixValidation validation = Validate(reply);

        Assert.False(validation.IsDegenerate);
        Assert.Equal([new VoiceFixCorrection(0, "12")], validation.Corrections);
    }

    [Fact]
    public void Dict_envelope_without_corrections_is_valid_with_zero_corrections()
    {
        VoiceFixValidation validation = Validate("""{"corrections": []}""");

        Assert.False(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
    }

    [Fact]
    public void Empty_content_is_degenerate()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate("", log: log);

        Assert.True(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal(
            ["voice-fix block 'chapter 1': degenerate reason=no parseable array"],
            log);
    }

    [Fact]
    public void Array_whose_every_item_is_invalid_is_degenerate()
    {
        var log = new List<string>();

        VoiceFixValidation validation = Validate(
            """[42, {"i": 0, "code": "Tom"}]""", log: log);

        Assert.True(validation.IsDegenerate);
        Assert.Empty(validation.Corrections);
        Assert.Equal(2, log.Count);
        Assert.All(log, line => Assert.Contains("class=invalid", line, StringComparison.Ordinal));
    }
}
