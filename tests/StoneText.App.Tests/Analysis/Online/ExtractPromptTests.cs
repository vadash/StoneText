using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// Wording-independent prompt structure shared by online stages: message roles, example JSON,
/// hashed sentence keys, read-only overlap keys, and normalized speaker facts.
/// </summary>
public sealed class ExtractPromptTests
{
    [Fact]
    public void Default_build_sends_only_system_and_user_with_no_assistant_prefill()
    {
        IReadOnlyList<OnlinePromptMessage> messages = ExtractPrompt.BuildExtractPrompt("Hello");

        Assert.Equal(["system", "user"], messages.Select(message => message.Role).ToArray());
    }

    [Fact]
    public void Repeat_prompt_duplicates_the_user_message_after_the_first()
    {
        IReadOnlyList<OnlinePromptMessage> messages = ExtractPrompt.BuildExtractPrompt("Hello", repeatPrompt: true);

        Assert.Equal(["system", "user", "user"], messages.Select(message => message.Role).ToArray());
        Assert.Equal(messages[1].Content, messages[2].Content);
    }

    [Fact]
    public void Examples_have_valid_character_lists_and_bounded_reasoning()
    {
        IReadOnlyList<OnlinePromptExample> examples = ExtractPrompt.GetExtractExamples();

        Assert.Equal(4, examples.Count);
        foreach (OnlinePromptExample example in examples)
        {
            using JsonDocument output = JsonDocument.Parse(example.Output);
            JsonElement root = output.RootElement;
            AssertBoundedReasoning(root);
            Assert.True(root.TryGetProperty("characters", out JsonElement characters));
            Assert.Equal(JsonValueKind.Array, characters.ValueKind);
            Assert.NotEmpty(characters.EnumerateArray());
            foreach (JsonElement character in characters.EnumerateArray())
            {
                Assert.True(character.TryGetProperty("canonicalName", out JsonElement canonicalName));
                Assert.Equal(JsonValueKind.String, canonicalName.ValueKind);
                Assert.False(string.IsNullOrWhiteSpace(canonicalName.GetString()));
                Assert.True(character.TryGetProperty("variations", out JsonElement variations));
                Assert.Equal(JsonValueKind.Array, variations.ValueKind);
                string[] names = variations.EnumerateArray().Select(variation =>
                {
                    Assert.Equal(JsonValueKind.String, variation.ValueKind);
                    return variation.GetString()!;
                }).ToArray();
                Assert.Contains(canonicalName.GetString()!, names);
                Assert.True(character.TryGetProperty("gender", out JsonElement gender));
                Assert.True(gender.GetString() is "male" or "female" or "unknown");
                if (character.TryGetProperty("viewpoint", out JsonElement viewpoint))
                {
                    Assert.True(viewpoint.ValueKind is JsonValueKind.True or JsonValueKind.False);
                }
            }
        }
    }

    [Fact]
    public void Schema_describes_character_name_variations_gender_and_viewpoint_fields()
    {
        using JsonDocument schema = JsonDocument.Parse(ExtractPrompt.ExtractSchemaText);
        JsonElement root = schema.RootElement;

        Assert.Equal(JsonValueKind.Null, root.GetProperty("reasoning").ValueKind);
        JsonElement characters = root.GetProperty("characters");
        Assert.Equal(JsonValueKind.Array, characters.ValueKind);
        JsonElement character = Assert.Single(characters.EnumerateArray());
        Assert.Equal(JsonValueKind.String, character.GetProperty("canonicalName").ValueKind);
        Assert.Equal(JsonValueKind.Array, character.GetProperty("variations").ValueKind);
        Assert.True(character.GetProperty("gender").GetString() is "male" or "female" or "unknown");
        Assert.True(character.GetProperty("viewpoint").ValueKind is JsonValueKind.True or JsonValueKind.False);
    }

    [Fact]
    public void FormatExamples_filters_by_language_without_reordering()
    {
        IReadOnlyList<OnlinePromptExample> examples =
        [
            new("E", "{}", "(EN/X)"),
            new("C", "{}", "(CN/X)"),
            new("U", "{}"),
        ];

        MatchCollection rendered = Regex.Matches(
            PromptTopology.FormatExamples(examples, "en"),
            @"(?s)<example_\d+>\s*<input>(.*?)</input>\s*<ideal_output>(.*?)</ideal_output>\s*</example_\d+>");

        Assert.Equal(2, rendered.Count);
        Assert.Equal(["E", "U"], rendered.Select(match => match.Groups[1].Value.Trim()).ToArray());
        Assert.Equal(["{}", "{}"], rendered.Select(match => match.Groups[2].Value.Trim()).ToArray());
    }

    [Fact]
    public void Overlap_context_uses_stable_hashed_read_only_keys_and_stays_empty_when_absent()
    {
        string[] overlap = ["Prev one.", "Prev two."];
        string context = PromptTopology.FormatOverlapContext(overlap);
        string[] lines = Section(context, "previous_context_do_not_assign").Split('\n');
        MatchCollection entries = Regex.Matches(
            string.Join('\n', lines),
            @"(?m)^\[([0-9a-z]{2})\] (.*)$");

        Assert.Equal(overlap.Length, lines.Length);
        Assert.Equal(overlap.Length, entries.Count);
        Assert.Equal(overlap, entries.Select(entry => entry.Groups[2].Value).ToArray());
        string[] keys = entries.Select(entry => entry.Groups[1].Value).ToArray();
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(context, PromptTopology.FormatOverlapContext(overlap));
        Assert.DoesNotContain(
            PromptTopology.BuildSentenceKeys(0, 20, overlap),
            key => keys.Contains(key, StringComparer.Ordinal));
        Assert.Equal(string.Empty, PromptTopology.FormatOverlapContext([]));
        Assert.Equal(string.Empty, PromptTopology.FormatOverlapContext(null));
    }

    [Fact]
    public void Speaker_code_roster_normalizes_code_name_gender_and_alias_facts()
    {
        IReadOnlyList<OnlineCharacter> characters =
        [
            new("Simon Belias", ["Simon Belias", "Simon"], "male"),
            new("Magda", ["Magda"], "female"),
            new("UNNAMED_Guard_1", ["UNNAMED_Guard_1"], "unknown"),
        ];
        var nameToCode = new Dictionary<string, string>
        {
            ["Simon Belias"] = "A1",
            ["Magda"] = "B2",
            ["UNNAMED_Guard_1"] = "C3",
        };

        SpeakerFact[] facts = ParseSpeakerFacts(PromptTopology.FormatSpeakerCodeList(characters, nameToCode));

        Assert.Equal(["A1", "B2"], facts.Take(2).Select(fact => fact.Code).ToArray());
        Assert.Equal(["Simon Belias", "Magda"], facts.Take(2).Select(fact => fact.Name).ToArray());
        Assert.Equal(["male", "female"], facts.Take(2).Select(fact => fact.Gender!).ToArray());
        Assert.Equal([["Simon"], []], facts.Take(2).Select(fact => fact.Aliases.ToArray()).ToArray());
        SpeakerFact[] unnamed = facts.Where(fact => fact.Name == "UNNAMED_Guard_1").ToArray();
        Assert.NotEmpty(unnamed);
        Assert.All(unnamed, fact =>
        {
            Assert.Equal("C3", fact.Code);
            Assert.Null(fact.Gender);
            Assert.Empty(fact.Aliases);
        });
    }

    [Fact]
    public void Numbered_paragraphs_pair_keyed_sentences_and_leave_narration_unkeyed()
    {
        string paragraphs = PromptTopology.FormatNumberedParagraphs(
            ["Hello.", "The door opened.", "Hi."],
            ["a1", null, "z9"]);
        MatchCollection keyed = Regex.Matches(paragraphs, @"(?m)^\[([0-9a-z]+)\] (.*)$");
        string narration = Assert.Single(paragraphs.Split('\n'), line => !line.StartsWith('['));

        Assert.Equal([("a1", "Hello."), ("z9", "Hi.")], keyed.Select(match => (match.Groups[1].Value, match.Groups[2].Value)).ToArray());
        Assert.Equal("The door opened.", narration[(narration.IndexOf(' ') + 1)..]);
    }

    [Fact]
    public void Sentence_keys_widen_to_three_lowercase_base36_characters_above_1296_sentences()
    {
        IReadOnlyList<string> keys = PromptTopology.BuildSentenceKeys(2, 1297, null);

        Assert.Equal(1297, keys.Count);
        Assert.All(keys, key => Assert.Matches("^[0-9a-z]{3}$", key));
        Assert.Equal(1297, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Sentence_keys_are_unique_per_block_and_stay_clear_of_read_only_overlap_keys()
    {
        string[] overlap = ["Prev one.", "Prev two."];
        IReadOnlyList<string> block0 = PromptTopology.BuildSentenceKeys(0, 20, overlap);
        IReadOnlyList<string> block1 = PromptTopology.BuildSentenceKeys(1, 20, overlap);
        IReadOnlyList<string> overlapKeys = PromptTopology.BuildOverlapKeys(overlap);

        Assert.Equal(20, block0.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(20, block1.Distinct(StringComparer.Ordinal).Count());
        Assert.NotEqual(block0.ToArray(), block1.ToArray());
        Assert.DoesNotContain(block0, key => overlapKeys.Contains(key, StringComparer.Ordinal));
        Assert.DoesNotContain(block1, key => overlapKeys.Contains(key, StringComparer.Ordinal));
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
            "An extract reasoning step stays at most five words."));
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

    private static SpeakerFact[] ParseSpeakerFacts(string roster) =>
        Regex.Matches(
            roster,
            @"(?m)^- (?<code>[0-9A-Z]+) = (?<name>.+?)(?: \[(?<gender>male|female|unknown)\])?(?: \(aliases: (?<aliases>[^)]*)\))?(?: \(point of view: .*\))?$")
            .Select(match => new SpeakerFact(
                match.Groups["code"].Value,
                match.Groups["name"].Value,
                match.Groups["gender"].Success ? match.Groups["gender"].Value : null,
                match.Groups["aliases"].Success
                    ? match.Groups["aliases"].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries)
                    : []))
            .ToArray();

    private sealed record SpeakerFact(
        string Code,
        string Name,
        string? Gender,
        IReadOnlyList<string> Aliases);
}
