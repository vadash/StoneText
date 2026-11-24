using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The assign prompt's wording-independent structure: message roles, repetition, hashed keys,
/// read-only overlap context, and machine-valid assignment examples and schema.
/// </summary>
public sealed class AssignPromptTests
{
    [Fact]
    public void Default_build_sends_only_system_and_user_with_no_assistant_prefill()
    {
        IReadOnlyList<OnlinePromptMessage> messages = AssignPrompt.BuildAssignPrompt(AssignCharacters, AssignCodes, AssignParagraphs);

        Assert.Equal(["system", "user"], messages.Select(message => message.Role).ToArray());
    }

    [Fact]
    public void Repeat_prompt_duplicates_the_user_message_after_the_first()
    {
        IReadOnlyList<OnlinePromptMessage> messages = AssignPrompt.BuildAssignPrompt(AssignCharacters, AssignCodes, AssignParagraphs, repeatPrompt: true);

        Assert.Equal(["system", "user", "user"], messages.Select(message => message.Role).ToArray());
        Assert.Equal(messages[1].Content, messages[2].Content);
    }

    [Fact]
    public void Overlap_context_uses_hashed_read_only_keys_that_never_name_assignable_sentences()
    {
        string[] overlap = ["Prev one.", "Prev two."];
        IReadOnlyList<OnlinePromptMessage> messages = AssignPrompt.BuildAssignPrompt(
            AssignCharacters, AssignCodes, AssignParagraphs, overlap);
        string user = messages[1].Content;
        MatchCollection overlapEntries = Regex.Matches(
            Section(user, "previous_context_do_not_assign"),
            @"(?m)^\[([0-9a-z]{2})\] (.*)$");
        string[] overlapKeys = overlapEntries.Select(entry => entry.Groups[1].Value).ToArray();
        string[] numberedKeys = Regex.Matches(
                Section(user, "numbered_paragraphs"),
                @"(?m)^\[([0-9a-z]{2,3})\] ")
            .Select(match => match.Groups[1].Value)
            .ToArray();

        Assert.Equal(overlap, overlapEntries.Select(entry => entry.Groups[2].Value).ToArray());
        Assert.Equal(AssignParagraphs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, numberedKeys.Length);
        Assert.DoesNotContain(numberedKeys, key => overlapKeys.Contains(key, StringComparer.Ordinal));

        string withoutOverlap = AssignPrompt.BuildAssignPrompt(AssignCharacters, AssignCodes, AssignParagraphs)[1].Content;
        string body = withoutOverlap[..withoutOverlap.IndexOf("<numbered_paragraphs>\n", StringComparison.Ordinal)];
        Assert.False(body.Contains("<previous_context_do_not_assign>", StringComparison.Ordinal));
    }

    [Fact]
    public void Examples_have_valid_assignment_maps_and_reasoning_shape()
    {
        IReadOnlyList<OnlinePromptExample> examples = AssignPrompt.GetAssignExamples();

        Assert.Equal(6, examples.Count);
        foreach (OnlinePromptExample example in examples)
        {
            using JsonDocument output = JsonDocument.Parse(example.Output);
            JsonElement root = output.RootElement;
            AssertReasoningShape(root);
            JsonElement assignments = root.GetProperty("assignments");
            Assert.Equal(JsonValueKind.Object, assignments.ValueKind);
            Assert.NotEmpty(assignments.EnumerateObject());
            string[] inputKeys = Regex.Matches(example.Input, @"(?m)^\[([0-9a-z]{2,3})\] ")
                .Select(match => match.Groups[1].Value)
                .ToArray();
            string[] inputCodes = Regex.Matches(example.Input, @"(?m)^- ([0-9A-Z]+) = ")
                .Select(match => match.Groups[1].Value)
                .ToArray();
            Assert.NotEmpty(inputKeys);
            Assert.NotEmpty(inputCodes);
            Assert.All(assignments.EnumerateObject(), assignment =>
            {
                Assert.Matches("^[0-9a-z]{2,3}$", assignment.Name);
                Assert.Equal(JsonValueKind.String, assignment.Value.ValueKind);
                string code = assignment.Value.GetString()!;
                Assert.Matches("^[0-9A-Z]{1,2}$", code);
                Assert.Contains(assignment.Name, inputKeys);
                Assert.Contains(code, inputCodes);
            });
        }
    }

    [Fact]
    public void Schema_uses_hashed_sentence_keys_and_short_speaker_codes()
    {
        int schemaEnd = AssignPrompt.AssignSchemaText.IndexOf("\n\n", StringComparison.Ordinal);
        Assert.True(schemaEnd > 0);
        using JsonDocument schema = JsonDocument.Parse(AssignPrompt.AssignSchemaText[..schemaEnd]);
        JsonElement root = schema.RootElement;
        JsonElement assignments = root.GetProperty("assignments");

        Assert.Equal(JsonValueKind.Null, root.GetProperty("reasoning").ValueKind);
        Assert.Equal(JsonValueKind.Object, assignments.ValueKind);
        Assert.True(assignments.EnumerateObject().Count() >= 2);
        Assert.All(assignments.EnumerateObject(), assignment =>
        {
            Assert.Matches("^[0-9a-z]{2,3}$", assignment.Name);
            Assert.Equal(JsonValueKind.String, assignment.Value.ValueKind);
            Assert.Matches("^[0-9A-Z]{1,2}$", assignment.Value.GetString()!);
        });
    }

    private static void AssertReasoningShape(JsonElement root)
    {
        Assert.True(root.TryGetProperty("reasoning", out JsonElement reasoning));
        if (reasoning.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        Assert.Equal(JsonValueKind.String, reasoning.ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(reasoning.GetString()));
    }

    private static string Section(string prompt, string name)
    {
        string opening = "<" + name + ">\n";
        int start = prompt.IndexOf(opening, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += opening.Length;
        int end = prompt.IndexOf("\n</" + name + ">", start, StringComparison.Ordinal);
        Assert.True(end >= 0);
        return prompt[start..end];
    }

    private static readonly IReadOnlyList<OnlineCharacter> AssignCharacters =
    [
        new("John", ["John"], "male"),
        new("Mary", ["Mary"], "female"),
        new("System", ["System"], "female"),
    ];

    private static readonly IReadOnlyDictionary<string, string> AssignCodes = new Dictionary<string, string>
    {
        ["John"] = "A3",
        ["Mary"] = "B2",
        ["System"] = "C9",
    };

    private const string AssignParagraphs = """
[a1] John walked in.
[z9] "Hi," Mary said.
""";
}
