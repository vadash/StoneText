using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The merge prompt's wording-independent structure: message roles, repetition, numbered
/// character facts, and machine-valid merge examples with bounded reasoning.
/// </summary>
public sealed class MergePromptTests
{
    [Fact]
    public void Default_build_sends_only_system_and_user_with_no_assistant_prefill()
    {
        IReadOnlyList<OnlinePromptMessage> messages = MergePrompt.BuildMergePrompt(MergeCharacters);

        Assert.Equal(["system", "user"], messages.Select(message => message.Role).ToArray());
    }

    [Fact]
    public void Repeat_prompt_duplicates_the_user_message_after_the_first()
    {
        IReadOnlyList<OnlinePromptMessage> messages = MergePrompt.BuildMergePrompt(MergeCharacters, repeatPrompt: true);

        Assert.Equal(["system", "user", "user"], messages.Select(message => message.Role).ToArray());
        Assert.Equal(messages[1].Content, messages[2].Content);
    }

    [Fact]
    public void Character_list_preserves_canonical_variations_and_gender_as_structured_facts()
    {
        IReadOnlyList<OnlinePromptMessage> messages = MergePrompt.BuildMergePrompt(MergeCharacters);
        string list = Section(messages[1].Content, "character_list");
        MatchCollection entries = Regex.Matches(
            list,
            @"(?m)^(\d+)\. canonicalName: ""(?<name>[^""]*)"", variations: (?<variations>\[[^\n]*\]), gender: (?<gender>male|female|unknown)$");

        Assert.Equal(MergeCharacters.Count, entries.Count);
        for (int index = 0; index < entries.Count; index++)
        {
            Match entry = entries[index];
            OnlineCharacter character = MergeCharacters[index];
            Assert.Equal(index, int.Parse(entry.Groups[1].Value, CultureInfo.InvariantCulture));
            Assert.Equal(character.CanonicalName, entry.Groups["name"].Value);
            Assert.Equal(character.Gender, entry.Groups["gender"].Value);
            Assert.Equal(
                character.Variations,
                JsonSerializer.Deserialize<string[]>(entry.Groups["variations"].Value));
        }
    }

    [Fact]
    public void Examples_have_valid_merge_groups_and_bounded_reasoning()
    {
        IReadOnlyList<OnlinePromptExample> examples = MergePrompt.GetMergeExamples();

        Assert.Equal(4, examples.Count);
        foreach (OnlinePromptExample example in examples)
        {
            using JsonDocument output = JsonDocument.Parse(example.Output);
            JsonElement root = output.RootElement;
            AssertBoundedReasoning(root);
            Assert.True(root.TryGetProperty("merges", out JsonElement merges));
            Assert.Equal(JsonValueKind.Array, merges.ValueKind);
            foreach (JsonElement group in merges.EnumerateArray())
            {
                Assert.Equal(JsonValueKind.Array, group.ValueKind);
                int[] indices = group.EnumerateArray().Select(index =>
                {
                    Assert.Equal(JsonValueKind.Number, index.ValueKind);
                    Assert.True(index.TryGetInt32(out int value));
                    Assert.True(value >= 0);
                    return value;
                }).ToArray();
                Assert.True(indices.Length >= 2);
                Assert.Equal(indices.Length, indices.Distinct().Count());
            }
        }
    }

    private static void AssertBoundedReasoning(JsonElement root)
    {
        Assert.True(root.TryGetProperty("reasoning", out JsonElement reasoning));
        if (reasoning.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        Assert.Equal(JsonValueKind.String, reasoning.ValueKind);
        string[] steps = reasoning.GetString()!.Split('.', StringSplitOptions.RemoveEmptyEntries);
        Assert.All(steps, step => Assert.True(
            step.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 5,
            "A merge reasoning step stays at most five words."));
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

    private static readonly IReadOnlyList<OnlineCharacter> MergeCharacters =
    [
        new("System", ["System"], "female"),
        new("Interface", ["Interface"], "female"),
        new("Alexander Gray", ["Alexander Gray", "Alex"], "male"),
    ];
}
