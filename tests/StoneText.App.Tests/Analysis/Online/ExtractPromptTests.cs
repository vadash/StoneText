using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// Prompt facts that change attribution: stable sentence keys, read-only overlap, normalized
/// speaker roster, and narration lines that cannot become assignment targets.
/// </summary>
public sealed class ExtractPromptTests
{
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
