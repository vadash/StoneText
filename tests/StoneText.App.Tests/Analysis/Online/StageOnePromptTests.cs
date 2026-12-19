using System.Text.RegularExpressions;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// Stage 1 prompt formats: the flat schema for thinking models, the micro-grounded schema
/// for non-thinking models, and the reply parser that accepts both assignment shapes.
/// </summary>
public sealed class StageOnePromptTests
{
    [Fact]
    public void Rules_name_the_embedded_fragment_bracket_and_epigraph_cases()
    {
        string rules = StageOnePrompt.Role + "\n" + StageOnePrompt.Rules;
        Assert.Contains("embedded", rules, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("epigraph", rules, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("scare quote", rules, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bracketed", rules, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Few_shot_example_separates_scare_and_label_fragments_from_italic_thought(bool grounded)
    {
        OnlinePromptExample example = StageOnePrompt.GetExamples(grounded)
            .Single(candidate => candidate.Input.Contains("[Focus]", StringComparison.Ordinal));
        Assert.Equal("(EN/StageOne)", example.Label);
        Dictionary<string, string> assignmentByText = AssignmentsByText(example);

        Assert.Equal("N", assignmentByText.Single(entry => entry.Key.Contains("‘safe’", StringComparison.Ordinal)).Value);
        Assert.Equal("N", assignmentByText.Single(entry => entry.Key.Contains("[Focus]", StringComparison.Ordinal)).Value);
        Assert.Equal("N", assignmentByText.Single(entry => entry.Key.Contains("Ward 12", StringComparison.Ordinal)).Value);

        string thought = Assert.Single(
            assignmentByText,
            entry => entry.Key.Contains("*Just hold on until dawn.", StringComparison.Ordinal)).Value;
        Assert.StartsWith("S", thought, StringComparison.Ordinal);

        string dialogue = Assert.Single(
            assignmentByText,
            entry => entry.Key.Contains("Open the shutters", StringComparison.Ordinal)).Value;
        Assert.Equal(thought, dialogue);
    }

    [Fact]
    public void Flat_and_grounded_examples_declare_the_same_speakers_and_assignments()
    {
        IReadOnlyList<OnlinePromptExample> flat = StageOnePrompt.GetExamples();
        IReadOnlyList<OnlinePromptExample> grounded = StageOnePrompt.GetExamples(grounded: true);

        Assert.Equal(3, flat.Count);
        Assert.Equal(flat.Count, grounded.Count);
        for (int index = 0; index < flat.Count; index++)
        {
            Assert.Equal(flat[index].Input, grounded[index].Input);
            Assert.DoesNotContain("reasoning", flat[index].Output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("reasoning", grounded[index].Output, StringComparison.OrdinalIgnoreCase);
            StageOneResult flatResult = StageOneResult.Parse(flat[index].Output, "stage1/example");
            StageOneResult groundedResult = StageOneResult.Parse(grounded[index].Output, "stage1/example");
            Assert.Equal(
                flatResult.Speakers.Select(speaker => speaker.Name),
                groundedResult.Speakers.Select(speaker => speaker.Name));
            Assert.Equal(flatResult.Assignments, groundedResult.Assignments);
        }

        StageOneResult first = StageOneResult.Parse(flat[0].Output, "stage1/example");
        Assert.Equal(["Kael", "System"], first.Speakers.Select(speaker => speaker.Name).ToArray());
        StageOneSpeaker system = first.Speakers.Single(speaker => speaker.Name == "System");
        Assert.Equal("unknown", system.Gender);
        Assert.Equal("unknown", system.Age);
        Assert.Equal(false, system.Proper);
    }

    [Fact]
    public void Schemas_carry_age_and_no_reasoning_field()
    {
        Assert.Contains("\"age\"", StageOnePrompt.SchemaText, StringComparison.Ordinal);
        Assert.Contains("\"assignments\": {", StageOnePrompt.SchemaText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reasoning\"", StageOnePrompt.SchemaText, StringComparison.Ordinal);
        Assert.Contains("\"age\"", StageOnePrompt.GroundedSchemaText, StringComparison.Ordinal);
        Assert.Contains("\"assignments\": [", StageOnePrompt.GroundedSchemaText, StringComparison.Ordinal);
        Assert.Contains("\"t\": \"speech\"", StageOnePrompt.GroundedSchemaText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reasoning\"", StageOnePrompt.GroundedSchemaText, StringComparison.Ordinal);
        Assert.Contains(
            "* **age**: \"child\", \"young\", \"adult\", \"elderly\", or \"unknown\".",
            PromptTopology.MirrorLanguageRules,
            StringComparison.Ordinal);
    }

    [Fact]
    public void BuildMessages_uses_the_flat_schema_by_default_and_the_grounded_schema_when_requested()
    {
        ChapterBlock block = OneLineBlock();
        string flat = string.Join(
            "\n",
            StageOnePrompt.BuildMessages(block).Select(message => message.Content));
        Assert.Contains("\"assignments\": {", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("\"t\": \"speech\"", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reasoning\"", flat, StringComparison.Ordinal);

        string grounded = string.Join(
            "\n",
            StageOnePrompt.BuildMessages(block, grounded: true).Select(message => message.Content));
        Assert.Contains("\"assignments\": [", grounded, StringComparison.Ordinal);
        Assert.Contains("* \"k\": exact line key", grounded, StringComparison.Ordinal);
        Assert.Contains("\"t\": \"speech\"", grounded, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reasoning\"", grounded, StringComparison.Ordinal);
    }

    [Fact]
    public void Overlap_context_is_plain_lines_without_keys()
    {
        Assert.Equal(
            "<prev>\nFirst line.\nSecond line.\n</prev>",
            PromptTopology.FormatOverlapContext(["First line.", "Second line."]));
        Assert.Equal("", PromptTopology.FormatOverlapContext(null));
        Assert.Equal("", PromptTopology.FormatOverlapContext([]));
    }

    [Fact]
    public void Cast_lines_mark_the_viewpoint_speaker_before_aliases()
    {
        var context = new StageOneCastContext(
            [
                new StageOneCastSpeaker("Alice", "female", ["Captain Alice"], Viewpoint: true),
                new StageOneCastSpeaker("Bob", "male", []),
            ],
            [],
            [new StageOneCastSpeaker("Carol", "female", [], Viewpoint: true)]);
        string user = StageOnePrompt.BuildMessages(OneLineBlock(), context)[1].Content;

        Assert.Contains("* Alice, female, viewpoint (aliases: Captain Alice)", user, StringComparison.Ordinal);
        Assert.Contains("* Bob, male", user, StringComparison.Ordinal);
        Assert.DoesNotContain("* Bob, male, viewpoint", user, StringComparison.Ordinal);
        Assert.Contains("* Carol, female, viewpoint", user, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_accepts_flat_assignments_and_normalizes_keys_and_codes()
    {
        StageOneResult result = StageOneResult.Parse(
            """
            {"speakers":[{"id":"S1","name":"Alice","gender":"female","age":"adult","viewpoint":false,"proper":true}],
             "assignments":{" [k7] ":" S1 ","k8":" n ","k9":" u ","":"S1","k10":"  "}}
            """,
            "stage1/block-0");

        Assert.Equal(3, result.Assignments.Count);
        Assert.Equal("S1", result.Assignments["k7"]);
        Assert.Equal("N", result.Assignments["k8"]);
        Assert.Equal("U", result.Assignments["k9"]);
    }

    [Fact]
    public void Parse_accepts_grounded_assignments_with_key_and_speaker_fallbacks()
    {
        StageOneResult result = StageOneResult.Parse(
            """
            {"speakers":[{"id":"S1","name":"Kael","gender":"male","age":"adult","viewpoint":false,"proper":true}],
             "assignments":[
               {"k":"k7","t":"speech","c":"Kael replied","s":"S1"},
               {"k":"[v9]","t":"speech","c":"someone yelled","s":" u "},
               {"key":"p2","t":"narration","c":"sign text","speaker":"n"},
               {"t":"speech","s":"S1"},
               {"k":"  ","s":"S1"}
             ]}
            """,
            "stage1/block-0");

        Assert.Equal(3, result.Assignments.Count);
        Assert.Equal("S1", result.Assignments["k7"]);
        Assert.Equal("U", result.Assignments["v9"]);
        Assert.Equal("N", result.Assignments["p2"]);
    }

    [Theory]
    [InlineData("```json\n{0}\n```")]
    [InlineData("```\n{0}\n```")]
    public void Parse_strips_markdown_code_fences(string template)
    {
        string json = string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            template,
            """{"speakers":[],"assignments":{"k1":"N"}}""");
        StageOneResult result = StageOneResult.Parse("  \n" + json + "\n  ", "stage1/block-0");

        Assert.Equal("N", result.Assignments["k1"]);
    }

    [Fact]
    public void Parse_rejects_assignments_that_are_neither_object_nor_array() =>
        Assert.Throws<AnalysisFailedException>(
            () => StageOneResult.Parse("""{"speakers":[],"assignments":5}""", "stage1/block-0"));

    private static ChapterBlock OneLineBlock() => new(
        0,
        0,
        [new KeyedSentence("\"Hello,\" she said.", new SourceSpan(0, 0, 17), "k1")],
        0,
        []);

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

        StageOneResult parsed = StageOneResult.Parse(example.Output, "stage1/example");
        var assignments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string code) in parsed.Assignments)
        {
            string? text = keyByText.SingleOrDefault(entry => entry.Value == key).Key;
            Assert.NotNull(text);
            assignments[text!] = code;
        }

        return assignments;
    }
}
