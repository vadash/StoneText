using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The draft plus QA routing at the online-analysis seam: a flawed draft is corrected by QA,
/// a failed QA keeps the draft, QA off returns the draft, draft failure resolves no codes,
/// a call below the 90% reference gate fails into the retry, residue above the gate drops,
/// and hashed sentence keys map back to absolute indices. Only resolved roster codes are
/// returned; the attribution module turns a missing index into the narrator.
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
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                return Task.FromResult<string?>(stage == "assign"
                    ? AssignmentsJson((keys[0], "B"), (keys[1], "A"))
                    : AssignmentsJson((keys[0], "A"), (keys[1], "B")));
            },
            true,
            3);

        Assert.Equal(
            [(0, "A"), (1, "B")],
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
                ? Task.FromResult<string?>(AssignmentsJsonFor(messages, "A", "B"))
                : Task.FromException<string?>(new InvalidOperationException("qa blew up")),
            true,
            1);

        Assert.Equal(
            [(0, "A"), (1, "B")],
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
            (messages, stage) => Task.FromResult<string?>(
                stage == "assign" ? AssignmentsJsonFor(messages, "A", "B") : null),
            true,
            1);

        Assert.Equal(
            [(0, "A"), (1, "B")],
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

                return Task.FromResult<string?>(AssignmentsJsonFor(messages, "A", "B"));
            },
            false,
            3);

        Assert.Equal(
            [(0, "A"), (1, "B")],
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
    public async Task Residue_unknown_speaker_code_is_dropped_above_the_gate()
    {
        string[] sentences = TenSentences();

        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            sentences,
            0,
            null,
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                (string Key, string Code)[] entries = keys
                    .Take(9)
                    .Select(key => (key, "A"))
                    .Append((keys[9], "ZZ"))
                    .ToArray();
                return Task.FromResult<string?>(AssignmentsJson(entries));
            },
            false,
            0);

        Assert.Equal(9, result.Count);
        Assert.Equal(Enumerable.Range(0, 9).ToArray(), result.Keys.OrderBy(index => index).ToArray());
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
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                return Task.FromResult<string?>(AssignmentsJson((keys[0], "A")));
            },
            false,
            0);

        Assert.Equal([(0, "A")], result.Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public async Task Hallucinated_keys_below_the_gate_fail_the_call_and_the_retry_fires()
    {
        int assignCalls = 0;

        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            TenSentences(),
            0,
            null,
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                assignCalls++;
                if (assignCalls == 1)
                {
                    (string Key, string Code)[] bad = keys
                        .Take(8)
                        .Select(key => (key, "A"))
                        .Append(("hallucinated-one", "A"))
                        .Append(("hallucinated-two", "A"))
                        .ToArray();
                    return Task.FromResult<string?>(AssignmentsJson(bad));
                }

                return Task.FromResult<string?>(
                    AssignmentsJson(keys.Select(key => (key, "A")).ToArray()));
            },
            false,
            1);

        Assert.Equal(2, assignCalls);
        Assert.Equal(10, result.Count);
        Assert.All(result.Values, code => Assert.Equal("A", code));
    }

    [Fact]
    public async Task Qa_below_the_gate_fails_the_call_and_the_retry_fires()
    {
        int qaCalls = 0;

        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            TenSentences(),
            0,
            null,
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                if (stage == "assign")
                {
                    return Task.FromResult<string?>(
                        AssignmentsJson(keys.Select(key => (key, "A")).ToArray()));
                }

                qaCalls++;
                if (qaCalls == 1)
                {
                    (string Key, string Code)[] bad = keys
                        .Take(8)
                        .Select(key => (key, "A"))
                        .Append(("hallucinated-one", "A"))
                        .Append(("hallucinated-two", "A"))
                        .ToArray();
                    return Task.FromResult<string?>(AssignmentsJson(bad));
                }

                return Task.FromResult<string?>(
                    AssignmentsJson(keys.Select(key => (key, "B")).ToArray()));
            },
            true,
            1);

        Assert.Equal(2, qaCalls);
        Assert.Equal(10, result.Count);
        Assert.All(result.Values, code => Assert.Equal("B", code));
    }

    [Fact]
    public async Task Validity_gate_rejects_eight_of_ten_and_accepts_nine_of_ten()
    {
        (int RejectedCalls, int RejectedResolved) = await RunAsync(validCount: 8);
        (int AcceptedCalls, int AcceptedResolved) = await RunAsync(validCount: 9);

        Assert.Equal(1, RejectedCalls);
        Assert.Equal(0, RejectedResolved);
        Assert.Equal(1, AcceptedCalls);
        Assert.Equal(9, AcceptedResolved);

        static async Task<(int Calls, int Resolved)> RunAsync(int validCount)
        {
            int calls = 0;
            IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
                Characters,
                NameToCode,
                TenSentences(),
                0,
                null,
                (messages, stage) =>
                {
                    calls++;
                    string[] keys = NumberedKeys(messages);
                    (string Key, string Code)[] entries = keys
                        .Take(validCount)
                        .Select(key => (key, "A"))
                        .Concat(keys.Skip(validCount).Select(key => (key, "ZZ")))
                        .ToArray();
                    return Task.FromResult<string?>(AssignmentsJson(entries));
                },
                false,
                0);
            return (calls, result.Count);
        }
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
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                return Task.FromResult<string?>(AssignmentsJson((keys[0], "C")));
            },
            false,
            0);

        Assert.Equal([(7, "C")], result.Select(entry => (entry.Key, entry.Value)).ToArray());
        Assert.Equal("female", Characters.Single(character => character.CanonicalName == "System").Gender);
    }

    [Fact]
    public async Task Overlap_keys_are_read_only_and_never_enter_the_assignment_map()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            TenSentences(),
            0,
            ["Previous line."],
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                string[] overlap = OverlapKeys(messages);
                (string Key, string Code)[] entries = keys
                    .Select(key => (key, "A"))
                    .Append((overlap[0], "A"))
                    .ToArray();
                return Task.FromResult<string?>(AssignmentsJson(entries));
            },
            false,
            0);

        Assert.Equal(Enumerable.Range(0, 10).ToArray(), result.Keys.OrderBy(index => index).ToArray());
    }

    [Fact]
    public async Task Numbered_keys_are_shuffled_fixed_width_lowercase_base36_and_repeat_per_block()
    {
        string[] first = await CapturedKeysAsync();
        string[] second = await CapturedKeysAsync();

        Assert.Equal(first, second);
        Assert.Equal(4, first.Distinct(StringComparer.Ordinal).Count());
        Assert.NotEqual(first.OrderBy(key => key, StringComparer.Ordinal).ToArray(), first);
        Assert.All(first, key =>
        {
            Assert.Equal(2, key.Length);
            Assert.All(key, character => Assert.Contains(character, "0123456789abcdefghijklmnopqrstuvwxyz"));
        });
        Assert.DoesNotContain(first, key => key is "0" or "1" or "2" or "3");

        static async Task<string[]> CapturedKeysAsync()
        {
            string[]? captured = null;
            await AssignWithQa.AssignBlockAsync(
                Characters,
                NameToCode,
                ["One.", "Two.", "Three.", "Four."],
                0,
                null,
                (messages, stage) =>
                {
                    captured = NumberedKeys(messages);
                    return Task.FromResult<string?>(AssignmentsJson());
                },
                false,
                0);
            return captured!;
        }
    }

    [Fact]
    public async Task Unassignable_sentences_render_as_bare_narration_lines_and_never_resolve()
    {
        string[] sentences = ["\"Hello,\" said Alice.", "The wind moved through the trees.", "\"Hi,\" said Bob."];
        string? promptText = null;
        int keyCount = 0;

        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            sentences,
            0,
            null,
            (messages, stage) =>
            {
                promptText = messages[^1].Content;
                string[] keys = NumberedKeys(messages);
                keyCount = keys.Length;
                return Task.FromResult<string?>(AssignmentsJson(keys.Select(key => (key, "B")).ToArray()));
            },
            false,
            0,
            assignable: [true, false, true]);

        Assert.Equal([0, 2], result.Keys.OrderBy(index => index).ToArray());
        Assert.All(result.Values, code => Assert.Equal("B", code));
        Assert.Equal(2, keyCount);
        string[] lines = NumberedSection(promptText!).Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.Matches(@"^\[[0-9a-z]{2}\] ""Hello,"" said Alice\.$", lines[0]);
        Assert.Equal("(narration) The wind moved through the trees.", lines[1]);
        Assert.Matches(@"^\[[0-9a-z]{2}\] ""Hi,"" said Bob\.$", lines[2]);
    }

    [Fact]
    public async Task Torn_model_output_maps_a_key_to_the_narrator_code()
    {
        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            ["\"Hello,\" said Alice.", "\"Oh.\" She smiled at him.", "\"Hi,\" said Bob."],
            0,
            null,
            (messages, stage) =>
            {
                string[] keys = NumberedKeys(messages);
                return Task.FromResult<string?>(
                    AssignmentsJson((keys[0], "A"), (keys[1], "N"), (keys[2], "B")));
            },
            false,
            0);

        Assert.Equal(
            [(0, "A"), (1, "N"), (2, "B")],
            result.OrderBy(entry => entry.Key).Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public async Task Narrator_abstention_counts_valid_at_the_ninety_percent_gate()
    {
        int calls = 0;

        IReadOnlyDictionary<int, string> result = await AssignWithQa.AssignBlockAsync(
            Characters,
            NameToCode,
            TenSentences(),
            0,
            null,
            (messages, stage) =>
            {
                calls++;
                string[] keys = NumberedKeys(messages);
                (string Key, string Code)[] entries = keys
                    .Take(8)
                    .Select(key => (key, "A"))
                    .Append((keys[8], "N"))
                    .Append(("hallucinated", "A"))
                    .ToArray();
                return Task.FromResult<string?>(AssignmentsJson(entries));
            },
            false,
            1);

        Assert.Equal(1, calls);
        Assert.Equal(9, result.Count);
        Assert.Equal("N", result[8]);
    }

    private static string[] TenSentences() =>
        Enumerable.Range(0, 10).Select(index => $"Sentence {index}.").ToArray();

    private static readonly Regex NumberedLine =
        new(@"^\[([0-9a-z]+)\] ", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static string[] NumberedKeys(IReadOnlyList<OnlinePromptMessage> messages)
    {
        string user = messages[^1].Content;
        int start = user.IndexOf("<numbered_paragraphs>\n", StringComparison.Ordinal)
            + "<numbered_paragraphs>\n".Length;
        int end = user.IndexOf("\n</numbered_paragraphs>", StringComparison.Ordinal);
        string block = user[start..end];
        return NumberedLine.Matches(block).Select(match => match.Groups[1].Value).ToArray();
    }

    private static string NumberedSection(string user)
    {
        int start = user.IndexOf("<numbered_paragraphs>\n", StringComparison.Ordinal)
            + "<numbered_paragraphs>\n".Length;
        int end = user.IndexOf("\n</numbered_paragraphs>", StringComparison.Ordinal);
        return user[start..end];
    }

    private static string[] OverlapKeys(IReadOnlyList<OnlinePromptMessage> messages)
    {
        string user = messages[^1].Content;
        int start = user.IndexOf("<previous_context_do_not_assign>\n", StringComparison.Ordinal)
            + "<previous_context_do_not_assign>\n".Length;
        int end = user.IndexOf("\n</previous_context_do_not_assign>", StringComparison.Ordinal);
        return NumberedLine.Matches(user[start..end])
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    private static string AssignmentsJsonFor(
        IReadOnlyList<OnlinePromptMessage> messages,
        params string[] codes)
    {
        string[] keys = NumberedKeys(messages);
        return AssignmentsJson(keys.Select((key, index) => (key, codes[index % codes.Length])).ToArray());
    }

    private static string AssignmentsJson(params (string Key, string Code)[] entries) =>
        "{\"reasoning\":\"x\",\"assignments\":{"
        + string.Join(",", entries.Select(entry => "\"" + entry.Key + "\":\"" + entry.Code + "\""))
        + "}}";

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
        ["System"] = "C",
    };
}
