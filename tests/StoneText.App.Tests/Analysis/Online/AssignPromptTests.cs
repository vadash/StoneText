using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// Read-only overlap context keeps previous-block keys out of the current assignment map.
/// </summary>
public sealed class AssignPromptTests
{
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
