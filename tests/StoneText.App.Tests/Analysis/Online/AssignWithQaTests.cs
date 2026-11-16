using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The draft plus QA routing at the online-analysis seam: a flawed draft is corrected by QA,
/// a failed QA keeps the draft, QA off returns the draft, draft failure resolves no codes,
/// unknown codes are omitted, and the System voice's roster code passes through. Only resolved
/// roster codes are returned, keyed by absolute sentence index; the attribution module turns a
/// missing index into the narrator.
/// </summary>
public sealed class AssignWithQaTests
{
    [Fact]
    public async Task Qa_corrects_a_flawed_draft_vocative_trap()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello Bob,\" said Alice.", "\"Hi Alice,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>(stage == "assign" ? FlawedDraftJson : FixedQaJson),
            true,
            3);

        Assert.Equal(
            [(0, "S001"), (1, "S002")],
            result.OrderBy(entry => entry.Key).Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public async Task Qa_failure_keeps_the_draft()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => stage == "assign"
                ? Task.FromResult<string?>(DraftJson)
                : Task.FromException<string?>(new InvalidOperationException("qa blew up")),
            true,
            1);

        Assert.Equal(
            [(0, "S001"), (1, "S002")],
            result.OrderBy(entry => entry.Key).Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public async Task Qa_null_answers_keep_the_draft()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>(stage == "assign" ? DraftJson : null),
            true,
            1);

        Assert.Equal(
            [(0, "S001"), (1, "S002")],
            result.OrderBy(entry => entry.Key).Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public async Task Qa_off_returns_the_draft_without_a_qa_call()
    {
        int qaCalls = 0;

        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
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

        Assert.Equal(
            [(0, "S001"), (1, "S002")],
            result.OrderBy(entry => entry.Key).Select(entry => (entry.Key, entry.Value)).ToArray());
        Assert.Equal(0, qaCalls);
    }

    [Fact]
    public async Task Draft_failure_resolves_no_codes()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>(null),
            true,
            1);

        Assert.Empty(result);
    }

    [Fact]
    public async Task Draft_parse_failure_resolves_no_codes()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>("{\"reasoning\":\"no assignments here\"}"),
            true,
            1);

        Assert.Empty(result);
    }

    [Fact]
    public async Task Unknown_speaker_code_is_omitted()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>("{\"reasoning\":\"x\",\"assignments\":{\"0\":\"ZZ\",\"1\":\"S002\"}}"),
            false,
            0);

        Assert.Equal([(1, "S002")], result.Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public async Task Missing_indices_are_omitted_for_the_module_to_fall_back()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello,\" said Alice.", "\"Hi,\" replied Bob."],
            0,
            null,
            (messages, stage) => Task.FromResult<string?>("{\"reasoning\":\"only one\",\"assignments\":{\"0\":\"S001\"}}"),
            false,
            0);

        Assert.Equal([(0, "S001")], result.Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public async Task System_voice_is_returned_as_a_roster_code_without_touching_gender()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["[Level up!]"],
            7,
            null,
            (messages, stage) => Task.FromResult<string?>("{\"reasoning\":\"sys\",\"assignments\":{\"0\":\"S003\"}}"),
            false,
            0);

        Assert.Equal([(7, "S003")], result.Select(entry => (entry.Key, entry.Value)).ToArray());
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
        ["Alice"] = "S001",
        ["Bob"] = "S002",
        ["System"] = "S003",
    };

    private const string FlawedDraftJson = "{\"reasoning\":\"assigning\",\"assignments\":{\"0\":\"S002\",\"1\":\"S001\"}}";

    private const string FixedQaJson = "{\"reasoning\":\"fixed vocative trap\",\"assignments\":{\"0\":\"S001\",\"1\":\"S002\"}}";

    private const string DraftJson = "{\"reasoning\":\"draft\",\"assignments\":{\"0\":\"S001\",\"1\":\"S002\"}}";
}
