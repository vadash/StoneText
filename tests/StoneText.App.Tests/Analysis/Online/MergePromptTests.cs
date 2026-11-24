using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The merge prompt carries each canonical name, alias set, and gender fact that voting uses.
/// </summary>
public sealed class MergePromptTests
{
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
