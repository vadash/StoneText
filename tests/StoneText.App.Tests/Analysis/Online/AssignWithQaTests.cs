using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The draft plus QA routing at the online-analysis seam: a flawed draft is corrected by QA,
/// a failed QA keeps the draft, QA off returns the draft, draft failure falls back to narrator,
/// unknown codes become narrator, and the System voice passes through.
/// </summary>
public sealed class AssignWithQaTests
{
    [Fact]
    public async Task Qa_corrects_a_flawed_draft_vocative_trap()
    {
        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["\"Hello Bob,\" said Alice.", "\"Hi Alice,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>(stage == "assign" ? FlawedDraftJson : FixedQaJson),
            true,
            3);

        Assert.Equal(["Bob", "Alice"], result.Select(assignment => assignment.Speaker).ToArray());
        Assert.Equal([0, 1], result.Select(assignment => assignment.SentenceIndex).ToArray());
    }

    [Fact]
    public async Task Qa_failure_keeps_the_draft()
    {
        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => stage == "assign"
                ? Task.FromResult<string?>(DraftJson)
                : Task.FromException<string?>(new InvalidOperationException("qa blew up")),
            true,
            1);

        Assert.Equal(["Alice", "Bob"], result.Select(assignment => assignment.Speaker).ToArray());
    }

    [Fact]
    public async Task Qa_null_answers_keep_the_draft()
    {
        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>(stage == "assign" ? DraftJson : null),
            true,
            1);

        Assert.Equal(["Alice", "Bob"], result.Select(assignment => assignment.Speaker).ToArray());
    }

    [Fact]
    public async Task Qa_off_returns_the_draft_without_a_qa_call()
    {
        int qaCalls = 0;

        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) =>
            {
                if (stage == "qa")
                {
                    qaCalls++;
                }

                return Task.FromResult<string?>(stage == "assign" ? DraftJson : FixedQaJson);
            },
            false,
            3);

        Assert.Equal(["Alice", "Bob"], result.Select(assignment => assignment.Speaker).ToArray());
        Assert.Equal(0, qaCalls);
    }

    [Fact]
    public async Task Draft_failure_falls_back_to_narrator_for_every_sentence()
    {
        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>(null),
            true,
            1);

        Assert.Equal(["narrator", "narrator"], result.Select(assignment => assignment.Speaker).ToArray());
        Assert.Equal([0, 1], result.Select(assignment => assignment.SentenceIndex).ToArray());
    }

    [Fact]
    public async Task Draft_parse_failure_falls_back_to_narrator_for_every_sentence()
    {
        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>("{\"reasoning\":\"no assignments here\"}"),
            true,
            1);

        Assert.Equal(["narrator", "narrator"], result.Select(assignment => assignment.Speaker).ToArray());
    }

    [Fact]
    public async Task Unknown_speaker_code_becomes_narrator()
    {
        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>("{\"reasoning\":\"x\",\"assignments\":{\"0\":\"ZZ\",\"1\":\"B\"}}"),
            false,
            0);

        Assert.Equal(["narrator", "Bob"], result.Select(assignment => assignment.Speaker).ToArray());
    }

    [Fact]
    public async Task System_voice_is_assigned_without_touching_gender()
    {
        IReadOnlyList<AssignedSentence> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            CodeToName,
            ["[Level up!]"],
            7,
            null,
            (messages, stage) => Task.FromResult<string?>("{\"reasoning\":\"sys\",\"assignments\":{\"0\":\"S\"}}"),
            false,
            0);

        AssignedSentence single = Assert.Single(result);
        Assert.Equal(7, single.SentenceIndex);
        Assert.Equal("System", single.Speaker);
        Assert.Equal("female", Characters.Single(character => character.CanonicalName == "System").Gender);
    }

    private static readonly IReadOnlyList<OnlineCharacter> Characters =
    [
        new("Alice", ["Alice"], "female"),
        new("Bob", ["Bob"], "male"),
        new("System", ["System"], "female"),
    ];

    private static readonly IReadOnlyDictionary<string, string> NameToCode = new Dictionary<string, string>
    {
        ["Alice"] = "A",
        ["Bob"] = "B",
        ["System"] = "S",
    };

    private static readonly IReadOnlyDictionary<string, string> CodeToName = new Dictionary<string, string>
    {
        ["A"] = "Alice",
        ["B"] = "Bob",
        ["S"] = "System",
    };

    private const string FlawedDraftJson = "{\"reasoning\":\"assigning\",\"assignments\":{\"0\":\"A\",\"1\":\"B\"}}";

    private const string FixedQaJson = "{\"reasoning\":\"fixed vocative trap\",\"assignments\":{\"0\":\"B\",\"1\":\"A\"}}";

    private const string DraftJson = "{\"reasoning\":\"draft\",\"assignments\":{\"0\":\"A\",\"1\":\"B\"}}";
}
