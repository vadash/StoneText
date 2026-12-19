using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The Stage 1 few-shot set must teach the narrator discrimination the golden labels enforce:
/// embedded scare fragments, bracketed terms, and written labels are narrator text, while a
/// standalone italic thought belongs to its thinker.
/// </summary>
public sealed class StageOnePromptTests
{
    [Fact]
    public void Rules_name_the_embedded_fragment_bracket_and_epigraph_cases()
    {
        string rules = StageOnePrompt.Role + "\n" + StageOnePrompt.Rules;
        Assert.Contains("embedded", rules, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("epigraph", rules, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[Stamina]", rules, StringComparison.Ordinal);
    }

    [Fact]
    public void Few_shot_example_separates_scare_and_label_fragments_from_italic_thought()
    {
        OnlinePromptExample example = StageOnePrompt.GetExamples()
            .Single(candidate => candidate.Input.Contains("[Stamina]", StringComparison.Ordinal));
        Dictionary<string, string> assignmentByText = AssignmentsByText(example);

        Assert.Equal("N", assignmentByText.Single(entry => entry.Key.Contains("‘home’", StringComparison.Ordinal)).Value);
        Assert.Equal("N", assignmentByText.Single(entry => entry.Key.Contains("[Stamina]", StringComparison.Ordinal)).Value);
        Assert.Equal("N", assignmentByText.Single(entry => entry.Key.Contains("151 West 101", StringComparison.Ordinal)).Value);

        string thought = Assert.Single(
            assignmentByText,
            entry => entry.Key.Contains("*Not past this gate.", StringComparison.Ordinal)).Value;
        Assert.StartsWith("S", thought, StringComparison.Ordinal);

        string dialogue = Assert.Single(
            assignmentByText,
            entry => entry.Key.Contains("Hold the gate", StringComparison.Ordinal)).Value;
        Assert.Equal(thought, dialogue);
    }

    private static Dictionary<string, string> AssignmentsByText(OnlinePromptExample example)
    {
        var keyByText = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in example.Input.Split('\n'))
        {
            Match match = Regex.Match(line, @"^\[(?<key>[^\]]+)\]\s+(?<text>.*)$");
            if (match.Success)
            {
                keyByText[match.Groups["text"].Value] = match.Groups["key"].Value;
            }
        }

        using JsonDocument document = JsonDocument.Parse(example.Output);
        var assignments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty assignment in document.RootElement.GetProperty("assignments").EnumerateObject())
        {
            string? text = keyByText.SingleOrDefault(entry => entry.Value == assignment.Name).Key;
            Assert.NotNull(text);
            assignments[text!] = assignment.Value.GetString()!;
        }

        return assignments;
    }
}
