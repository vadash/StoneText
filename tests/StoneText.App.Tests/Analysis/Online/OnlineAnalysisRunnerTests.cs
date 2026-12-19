using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serilog.Events;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The live online pipeline at the chapter seam: one Stage 1 request per keyed block yields
/// block-local speaker projections, exact source spans, samples, and unknown-span routing.
/// </summary>
public sealed partial class OnlineAnalysisRunnerTests
{
    [Fact]
    public async Task Two_speakers_project_exact_spans_and_ignore_mentioned_and_unassigned_names()
    {
        const string aliceLine = "\"Hello,\" said Alice.";
        const string corinLine = "\"Welcome,\" said Corin.";
        string text = aliceLine + " " + corinLine + " Bob and Dana stayed silent.";
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker("S1", "Alice", "female"),
                new ScriptedSpeaker("S2", "Corin", "male"),
                new ScriptedSpeaker("S3", "Bob", "male"),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, aliceLine)] = "S1",
                [KeyFor(lines, corinLine)] = "S2",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview corin = result.Characters.Single(character => character.DisplayName == "Corin");
        Assert.Equal(["\"Hello,\""], SpanTexts(text, alice.Spans));
        Assert.Equal(["\"Welcome,\""], SpanTexts(text, corin.Spans));
        Assert.DoesNotContain(result.Characters, character => character.DisplayName is "Bob" or "Dana");
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Same_name_in_nearby_chapters_folds_into_one_row()
    {
        const string firstLine = "\"One,\" said Mara.";
        const string secondLine = "\"Two,\" said Mara.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, firstLine), new Chapter(1, secondLine)], Options(wire.AppDirectory));

        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal("Mara", mara.DisplayName);
        Assert.Equal("Mara", mara.CharacterId);
        Assert.Equal(2, mara.PassageCount);
        Assert.Equal([mara.CharacterId], mara.OriginalIds);
        Assert.Equal(
            ["\"One,\"", "\"Two,\""],
            SpanTexts(new Dictionary<int, string> { [0] = firstLine, [1] = secondLine }, mara.Spans));
        Assert.Equal("female", mara.GenderTagByOriginalId[mara.CharacterId]);
    }

    [Fact]
    public async Task Two_same_name_speakers_in_one_block_get_distinct_ordinal_identities()
    {
        const string firstLine = "\"One,\" said Mara.";
        const string secondLine = "\"Two,\" said Mara.";
        string text = firstLine + " " + secondLine;
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker("S1", "Mara", "female"),
                new ScriptedSpeaker("S2", "Mara", "female"),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, firstLine)] = "S1",
                [KeyFor(lines, secondLine)] = "S2",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview first = result.Characters.Single(character => character.DisplayName == "Mara (ch. 1)");
        CharacterReview second = result.Characters.Single(character => character.DisplayName == "Mara (ch. 1) (#2)");
        Assert.NotEqual(first.CharacterId, second.CharacterId);
        Assert.Equal([first.CharacterId], first.OriginalIds);
        Assert.Equal([second.CharacterId], second.OriginalIds);
        Assert.Equal(["\"One,\""], SpanTexts(text, first.Spans));
        Assert.Equal(["\"Two,\""], SpanTexts(text, second.Spans));
    }

    [Fact]
    public async Task Action_beat_in_a_dialogue_paragraph_stays_narration()
    {
        const string spoken = "\"Not now,\" Mara said.";
        const string beat = "She closed the door.";
        string text = spoken + " " + beat;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string> { [KeyFor(lines, spoken)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal(["\"Not now,\""], SpanTexts(text, mara.Spans));
        Assert.Empty(result.UnknownSpans);
        Assert.DoesNotContain(beat, SpanTexts(text, mara.Spans));
    }

    [Fact]
    public async Task Narrator_speech_tag_after_quoted_speech_stays_out_of_the_speaker_span()
    {
        const string spoken = "\"Hello,\"";
        const string tag = "said Alice.";
        string text = spoken + " " + tag;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string> { [KeyFor(lines, text)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal([spoken], SpanTexts(text, alice.Spans));
        Assert.Equal(1, alice.PassageCount);
        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([new Chapter(0, text)], result, 2000);
        Assert.Equal(["Alice", SynthesisChunkPlanner.NarratorRole], chunks.Select(chunk => chunk.Role));
        Assert.Equal([spoken, " " + tag], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public async Task Split_dialogue_sentence_projects_both_utterances_and_leaves_the_tag_to_the_narrator()
    {
        const string first = "\"Almost,\"";
        const string tag = "Grant replied,";
        const string second = "\"let's go.\"";
        string text = first + " " + tag + " " + second;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Grant", "male")],
            new Dictionary<string, string> { [KeyFor(lines, text)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview grant = Assert.Single(result.Characters);
        Assert.Equal([first, second], SpanTexts(text, grant.Spans));
        Assert.Equal(1, grant.PassageCount);
        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([new Chapter(0, text)], result, 2000);
        Assert.Equal(
            ["Grant", SynthesisChunkPlanner.NarratorRole, "Grant"],
            chunks.Select(chunk => chunk.Role));
        Assert.Equal([first, " " + tag + " ", second], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public async Task Leading_narrator_tag_stays_with_the_narrator_before_the_quoted_speech()
    {
        const string tag = "She sighed and whispered,";
        const string spoken = "\"Run.\"";
        string text = tag + " " + spoken;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string> { [KeyFor(lines, text)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal([spoken], SpanTexts(text, alice.Spans));
        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([new Chapter(0, text)], result, 2000);
        Assert.Equal([SynthesisChunkPlanner.NarratorRole, "Alice"], chunks.Select(chunk => chunk.Role));
        Assert.Equal([tag + " ", spoken], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public async Task System_bracket_inside_narration_projects_only_the_bracket_and_leaves_narration_to_the_narrator()
    {
        const string narration = "A chime rang:";
        const string bracket = "[Level Up!]";
        string text = narration + " " + bracket;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "System", "female")],
            new Dictionary<string, string> { [KeyFor(lines, text)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview system = Assert.Single(result.Characters);
        Assert.Equal("System", system.DisplayName);
        Assert.Equal([bracket], SpanTexts(text, system.Spans));
        Assert.Equal(1, system.PassageCount);
        IReadOnlyList<SynthesisChunk> chunks = SynthesisChunkPlanner.Plan([new Chapter(0, text)], result, 2000);
        Assert.Equal([SynthesisChunkPlanner.NarratorRole, "System"], chunks.Select(chunk => chunk.Role));
        Assert.Equal([narration + " ", bracket], chunks.Select(chunk => chunk.Text));
    }

    [Fact]
    public async Task Unknown_assignment_projects_only_the_utterance_span()
    {
        const string unknownTag = "She sighed and whispered,";
        const string unknownSpeech = "\"Run.\"";
        const string dialogue = "\"Hello,\" said Alice.";
        string text = unknownTag + " " + unknownSpeech + "\n" + dialogue;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, unknownTag + " " + unknownSpeech)] = "U",
                [KeyFor(lines, dialogue)] = "S1",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Single(result.Characters);
        Assert.Equal([unknownSpeech], SpanTexts(text, result.UnknownSpans));
    }

    [Fact]
    public async Task Punctuation_only_utterance_span_is_omitted_from_projected_spans()
    {
        const string dashLine = "He wrote \"—\" then left.";
        const string spokenLine = "\"Hello.\"";
        string text = dashLine + " " + spokenLine;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, dashLine)] = "S1",
                [KeyFor(lines, spokenLine)] = "S1",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal([spokenLine], SpanTexts(text, alice.Spans));
        Assert.Equal(2, alice.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Action_beat_after_an_american_close_quote_stays_narration()
    {
        const string spoken = "\"Yessir.\"";
        const string beat = "Grant points at an entry on his resume.";
        string text = spoken + " " + beat;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Grant", "male")],
            new Dictionary<string, string> { [KeyFor(lines, spoken)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview grant = Assert.Single(result.Characters);
        Assert.Equal([spoken], SpanTexts(text, grant.Spans));
        Assert.Empty(result.UnknownSpans);
        Assert.DoesNotContain(beat, SpanTexts(text, grant.Spans));
    }

    [Fact]
    public async Task Model_bare_role_with_many_passages_gets_a_chapter_suffix()
    {
        string text = string.Join(" ", Enumerable.Range(1, 5).Select(i => "\"Table " + i + ",\" the manager said."));
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Manager", "male", Proper: false)],
            lines.Where(line => line.Key is not null).ToDictionary(line => line.Key!, _ => "S1")));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview manager = Assert.Single(result.Characters);
        Assert.Equal("Manager (ch. 1)", manager.DisplayName);
        Assert.Equal("Manager (ch. 1)", manager.CharacterId);
        Assert.Equal(5, manager.PassageCount);
    }

    [Fact]
    public async Task Model_bare_role_does_not_fold_across_chapters()
    {
        const string first = "\"Soup,\" the nurse said. \"Seconds,\" the nurse said.";
        const string second = "\"Bread,\" the nurse said. \"Water,\" the nurse said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Nurse", "female", Proper: false)],
            lines.Where(line => line.Key is not null).ToDictionary(line => line.Key!, _ => "S1")));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, first), new Chapter(1, second)], Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        Assert.Contains(result.Characters, character => character.DisplayName == "Nurse (ch. 1)");
        Assert.Contains(result.Characters, character => character.DisplayName == "Nurse (ch. 2)");
    }

    [Fact]
    public async Task Model_proper_homograph_keeps_proper_behavior()
    {
        const string first = "\"One,\" Grant said.";
        const string second = "\"Two,\" Grant said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Grant", "male", Proper: true)],
            lines.Where(line => line.Key is not null).ToDictionary(line => line.Key!, _ => "S1")));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, first), new Chapter(1, second)], Options(wire.AppDirectory));

        CharacterReview grant = Assert.Single(result.Characters);
        Assert.Equal("Grant", grant.DisplayName);
        Assert.Equal("Grant", grant.CharacterId);
        Assert.Equal(2, grant.PassageCount);
    }

    [Fact]
    public async Task U_unknown_code_and_omitted_assignment_become_unknown_spans_in_reading_order()
    {
        const string first = "\"One,\" said Alice.";
        const string second = "\"Two,\" said Bob.";
        const string third = "\"Three,\" said Cara.";
        const string narration = "The wind moved.";
        string text = string.Join(" ", first, second, third, narration);
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, first)] = "S1",
                [KeyFor(lines, second)] = "U",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(["\"One,\""], SpanTexts(text, alice.Spans));
        Assert.Equal(["\"Two,\"", "\"Three,\""], SpanTexts(text, result.UnknownSpans));
        Assert.DoesNotContain(narration, SpanTexts(text, result.UnknownSpans));
    }

    [Fact]
    public async Task Zero_keyed_chapter_sends_no_request_and_contributes_nothing()
    {
        const string narration = "The wind moved through the trees. The rain kept falling.";
        const string dialogue = "\"Hello,\" said Alice.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, narration), new Chapter(1, dialogue)], Options(wire.AppDirectory));

        string prompt = Assert.Single(wire.UserPrompts);
        Assert.DoesNotContain("The wind moved", prompt, StringComparison.Ordinal);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(["\"Hello,\""], SpanTexts(dialogue, alice.Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Samples_take_the_first_three_assigned_sentences()
    {
        string[] sentences =
        [
            "\"One,\" said Mira.",
            "\"Two,\" said Mira.",
            "\"Three,\" said Mira.",
            "\"Four,\" said Mira.",
        ];
        string text = string.Join(" ", sentences);
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mira", "female")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, sentences[0])] = "S1",
                [KeyFor(lines, sentences[1])] = "S1",
                [KeyFor(lines, sentences[2])] = "S1",
                [KeyFor(lines, sentences[3])] = "S1",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview mira = Assert.Single(result.Characters);
        Assert.Equal(4, mira.PassageCount);
        Assert.Equal(4, mira.Spans.Count);
        Assert.Equal([sentences[0], sentences[1], sentences[2]], mira.Samples);
    }

    [Fact]
    public async Task Cyrillic_name_keeps_its_script_and_attribution()
    {
        const string text = "«Привет,» — сказал Иван.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Иван", "male")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview ivan = Assert.Single(result.Characters);
        Assert.Contains("Иван", ivan.DisplayName, StringComparison.Ordinal);
        Assert.Equal(["«Привет,»"], SpanTexts(text, ivan.Spans));
    }

    [Fact]
    public async Task Runner_sends_the_stage_one_request_contract()
    {
        const string spoken = "\"Hello,\" said Alice.";
        const string narration = "The wind moved through the trees.";
        string text = spoken + " " + narration;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string> { [KeyFor(lines, spoken)] = "S1" }));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        string system = Assert.Single(wire.SystemPrompts);
        string user = Assert.Single(wire.UserPrompts);
        Assert.Contains("stage 1", system, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"speakers\"", system, StringComparison.Ordinal);
        Assert.Contains("\"assignments\"", system, StringComparison.Ordinal);
        Assert.Contains("\"proper\"", user, StringComparison.Ordinal);
        Assert.Contains("first-person \"I\" narrator", user, StringComparison.Ordinal);
        Assert.Contains("\"speakers\"", user, StringComparison.Ordinal);
        Assert.Contains("\"assignments\"", user, StringComparison.Ordinal);
        Assert.Contains("Never omit a keyed line", user, StringComparison.Ordinal);
        Assert.Contains("<lines>", user, StringComparison.Ordinal);
        Assert.Contains("narrator", system, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"N\"", user, StringComparison.Ordinal);
        Assert.DoesNotContain("(narration)", user, StringComparison.Ordinal);
        Assert.Matches(@"\[[0-9a-z]{2,3}\] " + Regex.Escape(spoken), user);
        Assert.Contains(user.Split('\n'), line => line == narration);
    }

    [Fact]
    public async Task No_assignment_to_a_declared_speaker_fails_naming_the_first_block()
    {
        const string text = "\"Hello,\" said Alice.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "U" }));

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => new OnlineAnalysisRunner(wire.ClientFactory)
                .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory)));

        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
        Assert.Contains("stage1/block-0", failure.Message, StringComparison.Ordinal);
        Assert.Single(wire.UserPrompts);
    }

    [Fact]
    public async Task Zero_attribution_names_the_first_keyed_block_not_a_keyless_earlier_chapter()
    {
        const string narration = "The wind moved through the trees. The rain kept falling.";
        const string dialogue = "\"Who spoke?\" a voice asked.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Unknown", "unknown")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "U" }));

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => new OnlineAnalysisRunner(wire.ClientFactory)
                .AnalyzeAsync(
                    [new Chapter(0, narration), new Chapter(1, dialogue)],
                    Options(wire.AppDirectory)));

        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
        Assert.Contains("stage1/block-1", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("stage1/block-0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnalyzeOnline_projects_stage_one_rows_through_the_workflow()
    {
        const string spoken = "\"Hello,\" said Alice.";
        const string unknown = "\"Who goes there?\" a voice called.";
        const string narration = "The wind moved through the trees.";
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-stage-one");
        string epub = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "One", [spoken, unknown, narration])
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "stage-one.epub");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot);
        workflow.Import(epub);
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, spoken)] = "S1",
                [KeyFor(lines, unknown)] = "U",
            }));
        File.WriteAllText(
            Path.Combine(wire.AppDirectory, ".env"),
            """{"name":"primary","type":"openai","url":"https://llm.example.com/v1","key":"secret","model":"model-x","max_input_tokens":16000,"max_output_tokens":8000}""" + "\n");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = workflow.AnalyzeOnline(runner, Options(wire.AppDirectory, 1));

        Chapter chapter = Assert.Single(workflow.ReadSnapshot().Import!.IncludedChapters);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.Equal(["\"Hello,\""], SpanTexts(chapter.Text, alice.Spans));
        Assert.Equal(["\"Who goes there?\""], SpanTexts(chapter.Text, result.UnknownSpans));
        Assert.DoesNotContain(narration, SpanTexts(chapter.Text, result.UnknownSpans));
    }

    [Fact]
    public void Stage_one_parse_drops_the_reserved_U_speaker_id()
    {
        StageOneResult parsed = StageOneResult.Parse(
            """
            {
              "speakers": [
                { "id": "U", "name": "Unknown", "gender": "female", "viewpoint": false }
              ],
              "assignments": {}
            }
            """,
            "stage1/block-0");

        Assert.Empty(parsed.Speakers);
    }

    [Fact]
    public void Stage_one_parse_drops_the_reserved_N_speaker_id()
    {
        StageOneResult parsed = StageOneResult.Parse(
            """
            {
              "speakers": [
                { "id": "N", "name": "Narrator", "gender": "unknown", "viewpoint": false }
              ],
              "assignments": { "k1": "N" }
            }
            """,
            "stage1/block-0");

        Assert.Empty(parsed.Speakers);
    }

    [Fact]
    public async Task Narrator_codes_drop_from_projection_while_owned_text_stays_attributed()
    {
        const string spoken = "\"Wait.\"";
        const string scareQuote = "He called it “work.”";
        const string system = "[System] Quest complete.";
        const string sign = "The sign said “CLOSED.”";
        string text = string.Join("\n", spoken, scareQuote, system, sign);
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker("S1", "Mara", "female"),
                new ScriptedSpeaker("S2", "System", "female"),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, spoken)] = "S1",
                [KeyFor(lines, scareQuote)] = "N",
                [KeyFor(lines, system)] = "S2",
                [KeyFor(lines, sign)] = "N",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview mara = result.Characters.Single(character => character.DisplayName == "Mara");
        CharacterReview systemRow = result.Characters.Single(character => character.DisplayName == "System");
        Assert.Equal([spoken], SpanTexts(text, mara.Spans));
        Assert.Equal(["[System]"], SpanTexts(text, systemRow.Spans));
        Assert.Empty(result.UnknownSpans);
        Assert.DoesNotContain(scareQuote, SpanTexts(text, result.Characters.SelectMany(row => row.Spans)));
        Assert.DoesNotContain(sign, SpanTexts(text, result.Characters.SelectMany(row => row.Spans)));
    }

    [Fact]
    public async Task An_all_narrator_block_passes_the_gate_with_no_rows_and_no_unknown_spans()
    {
        const string first = "The sign said “CLOSED.”";
        const string second = "Someone called it “work.”";
        const string dialogue = "\"Hello,\" said Alice.";
        string text = first + "\n" + second;
        var wire = new StageOneWire(lines =>
        {
            string[] keys = [.. lines.Where(line => line.Key is not null).Select(line => line.Key!)];
            if (lines.Any(line => line.Text == first))
            {
                return Reply([], keys.ToDictionary(key => key, _ => "N"));
            }

            return Reply(
                [new ScriptedSpeaker("S1", "Alice", "female")],
                keys.ToDictionary(key => key, _ => "S1"));
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text), new Chapter(1, dialogue)], Options(wire.AppDirectory));

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.Equal(["\"Hello,\""], SpanTexts(dialogue, alice.Spans));
        Assert.Empty(result.UnknownSpans);
        Assert.Equal(2, wire.UserPrompts.Count);
    }

    [Fact]
    public async Task Pipeline_complete_log_counts_narrator_coded_sentences()
    {
        const string spoken = "\"Wait.\"";
        const string scareQuote = "He called it “work.”";
        string text = spoken + "\n" + scareQuote;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, spoken)] = "S1",
                [KeyFor(lines, scareQuote)] = "N",
            }));
        using var logs = new LogCapture();

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        LogEvent complete = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => logEvent.Properties.TryGetValue("OnlineEvent", out LogEventPropertyValue? value)
                && value.ToString() == "\"pipeline-complete\"");
        Assert.Equal(1, ((ScalarValue)complete.Properties["NarratorSentences"]).Value);
    }

    [Fact]
    public async Task Narrator_codes_on_a_real_chapter_drop_scare_quote_text_and_keep_dialogue()
    {
        Chapter chapter = FixtureChapter("sky-pride/14-dressing-human.json");
        string scareQuote = "full sized.";
        string dialogue = "Why do we keep getting attacked";
        var wire = new StageOneWire(lines =>
        {
            (string Key, string Text)[] keyed = [.. lines
                .Where(line => line.Key is not null)
                .Select(line => (line.Key!, line.Text))];
            Dictionary<string, string> assignments = keyed.ToDictionary(
                line => line.Key,
                _ => "N",
                StringComparer.Ordinal);
            foreach ((string key, string text) in keyed)
            {
                if (text.Contains(dialogue, StringComparison.Ordinal))
                {
                    assignments[key] = "S1";
                }
            }

            return Reply([new ScriptedSpeaker("S1", "Tian", "male")], assignments);
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([chapter], Options(wire.AppDirectory));

        CharacterReview tian = Assert.Single(result.Characters);
        Assert.Equal("Tian", tian.DisplayName);
        Assert.Contains(
            SpanTexts(chapter.Text, tian.Spans),
            span => span.Contains(dialogue, StringComparison.Ordinal));
        Assert.DoesNotContain(
            SpanTexts(chapter.Text, result.Characters.SelectMany(row => row.Spans)),
            span => span.Contains(scareQuote, StringComparison.Ordinal));
        Assert.DoesNotContain(
            SpanTexts(chapter.Text, result.UnknownSpans),
            span => span.Contains(scareQuote, StringComparison.Ordinal));
    }

    [Fact]
    public async Task System_labels_fold_into_one_fixed_unknown_row()
    {
        const string levelUpLine = "[Level Up!]";
        const string alertLine = "[Alert: Docking Bay 4 Pressurized]";
        string text = levelUpLine + "\n" + alertLine;
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker("S1", "Level Up", "male"),
                new ScriptedSpeaker("S2", "Alert", "unknown"),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, levelUpLine)] = "S1",
                [KeyFor(lines, alertLine)] = "S2",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview system = Assert.Single(result.Characters);
        Assert.Equal("System", system.CharacterId);
        Assert.Equal("System", system.DisplayName);
        Assert.Equal(2, system.PassageCount);
        Assert.Equal([levelUpLine, alertLine], SpanTexts(text, system.Spans));
        Assert.Equal("unknown", system.GenderTagByOriginalId["System"]);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task One_passage_system_label_keeps_the_system_row()
    {
        const string line = "[Level Up!]";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Level Up", "male")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory));

        CharacterReview system = Assert.Single(result.Characters);
        Assert.Equal("System", system.DisplayName);
        Assert.Equal(1, system.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Multi_word_system_labels_fold_into_the_system_row()
    {
        const string line = "[SYSTEM MESSAGE] Causality: 324";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "SYSTEM MESSAGE", "unknown")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory));

        CharacterReview system = Assert.Single(result.Characters);
        Assert.Equal("System", system.CharacterId);
        Assert.Equal("System", system.DisplayName);
        Assert.Equal("unknown", system.GenderTagByOriginalId["System"]);
        Assert.Equal(1, system.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Theory]
    [InlineData("SYSTEM MESSAGE", true)]
    [InlineData("[System Message]", true)]
    [InlineData("System Alert Notification", true)]
    [InlineData("Level Up Message", true)]
    [InlineData("Message", true)]
    [InlineData("Message Girl", false)]
    [InlineData("Elder Status", false)]
    [InlineData("Systematic", false)]
    public void System_label_classifier_covers_multi_word_notices(string name, bool expected) =>
        Assert.Equal(expected, StageOneProjection.IsSystemLabel(name));

    [Fact]
    public async Task Protagonist_with_one_passage_is_a_row()
    {
        const string line = "\"Onward,\" the protagonist said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Protagonist", "unknown")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory));

        CharacterReview protagonist = Assert.Single(result.Characters);
        Assert.Equal("Protagonist", protagonist.DisplayName);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task One_passage_descriptive_speaker_leaves_no_row_and_fails_naming_the_first_block()
    {
        const string line = "\"The gate is open,\" the majordomo said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "the majordomo", "unknown")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => new OnlineAnalysisRunner(wire.ClientFactory)
                .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory)));

        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
        Assert.Contains("stage1/block-0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Descriptive_speaker_with_two_passages_becomes_a_suffixed_row()
    {
        const string first = "\"The gate is open,\" the majordomo said.";
        const string second = "\"The hall is ready,\" the majordomo said.";
        string text = first + " " + second;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "the majordomo", "unknown")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, first)] = "S1",
                [KeyFor(lines, second)] = "S1",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview majordomo = Assert.Single(result.Characters);
        Assert.Equal("the majordomo (ch. 1)", majordomo.DisplayName);
        Assert.Equal(2, majordomo.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Bare_role_with_one_passage_is_unknown_and_a_proper_name_is_a_row()
    {
        const string bareLine = "\"Halt,\" the commander said.";
        const string properLine = "\"Advance,\" Commander Rix said.";
        string text = bareLine + " " + properLine;
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker("S1", "Commander", "male"),
                new ScriptedSpeaker("S2", "Commander Rix", "male"),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, bareLine)] = "S1",
                [KeyFor(lines, properLine)] = "S2",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview commander = Assert.Single(result.Characters);
        Assert.Equal("Commander Rix", commander.DisplayName);
        Assert.Equal(["\"Advance,\""], SpanTexts(text, commander.Spans));
        Assert.Equal(["\"Halt,\""], SpanTexts(text, result.UnknownSpans));
    }

    [Fact]
    public async Task Provider_suffixed_bare_role_with_one_passage_stays_unknown()
    {
        const string line = "\"Halt,\" the guard said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Guard_1", "male")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => new OnlineAnalysisRunner(wire.ClientFactory)
                .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory)));

        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
        Assert.Contains("stage1/block-0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bare_role_in_two_chapters_gets_distinct_chapter_suffixed_ids()
    {
        const string first = "\"One,\" the guard said.";
        const string second = "\"Two,\" the guard said.";
        const string third = "\"Three,\" the guard said.";
        const string fourth = "\"Four,\" the guard said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Guard", "unknown")],
            lines
                .Where(line => line.Key is not null)
                .ToDictionary(line => line.Key!, _ => "S1")));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, first + " " + second), new Chapter(1, third + " " + fourth)],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview firstGuard = result.Characters.Single(character => character.DisplayName == "Guard (ch. 1)");
        CharacterReview secondGuard = result.Characters.Single(character => character.DisplayName == "Guard (ch. 2)");
        Assert.NotEqual(firstGuard.CharacterId, secondGuard.CharacterId);
        Assert.Equal(2, firstGuard.PassageCount);
        Assert.Equal(2, secondGuard.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Cleaned_aliases_drop_other_names_possessives_and_titles()
    {
        const string sykoraLine = "\"We ride,\" Sykora said.";
        const string grantLine = "\"Ready,\" Grant said.";
        string text = sykoraLine + " " + grantLine;
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker(
                    "S1",
                    "Sykora",
                    "female",
                    Aliases: ["Grant's wife", "VORA'S SHIP", "Ajax", "Sergeant Ajax", "Fion", "Kora", "K"]),
                new ScriptedSpeaker("S2", "Grant", "male"),
                new ScriptedSpeaker("S3", "Sergeant Ajax", "male"),
                new ScriptedSpeaker("S4", "Fion", "unknown"),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, sykoraLine)] = "S1",
                [KeyFor(lines, grantLine)] = "S2",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        CharacterReview sykora = result.Characters.Single(character => character.DisplayName == "Sykora");
        Assert.Equal(["Kora", "K"], sykora.Aliases);
        Assert.DoesNotContain(result.Characters, character => character.DisplayName is "Ajax" or "Fion");
    }

    [Fact]
    public async Task Cleaned_aliases_drop_the_titles_and_cap_at_four()
    {
        const string line = "\"We ride,\" Sykora said.";
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker(
                    "S1",
                    "Sykora",
                    "female",
                    Aliases: ["the majordomo", "Majesty", "Princess", "Kora", "K", "K2", "K3"]),
            ],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory));

        CharacterReview sykora = Assert.Single(result.Characters);
        Assert.Equal(["Kora", "K", "K2", "K3"], sykora.Aliases);
    }

    [Fact]
    public async Task Same_name_in_two_chapters_keeps_distinct_identities_and_genders()
    {
        const string firstLine = "\"One,\" said Mara.";
        const string secondLine = "\"Two,\" said Mara.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == firstLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Mara", "female")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Mara", "male")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, firstLine), new Chapter(1, secondLine)], Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview first = result.Characters.Single(character => character.DisplayName == "Mara (ch. 1)");
        CharacterReview second = result.Characters.Single(character => character.DisplayName == "Mara (ch. 2)");
        Assert.NotEqual(first.CharacterId, second.CharacterId);
        Assert.Equal([first.CharacterId], first.OriginalIds);
        Assert.Equal([second.CharacterId], second.OriginalIds);
        Assert.Equal("female", first.GenderTagByOriginalId[first.CharacterId]);
        Assert.Equal("male", second.GenderTagByOriginalId[second.CharacterId]);
    }

    [Fact]
    public async Task Eighty_percent_keyed_coverage_with_valid_codes_is_accepted_without_retry()
    {
        string[] sentences =
        [
            "\"One,\" said Alice.",
            "\"Two,\" said Alice.",
            "\"Three,\" said Alice.",
            "\"Four,\" said Alice.",
            "\"Five,\" said Alice.",
        ];
        string text = string.Join(" ", sentences);
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string>
            {
                [KeyFor(lines, sentences[0])] = "S1",
                [KeyFor(lines, sentences[1])] = "S1",
                [KeyFor(lines, sentences[2])] = "S1",
                [KeyFor(lines, sentences[3])] = "S1",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Single(wire.UserPrompts);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(
            ["\"One,\"", "\"Two,\"", "\"Three,\"", "\"Four,\""],
            SpanTexts(text, alice.Spans));
        Assert.Equal(["\"Five,\""], SpanTexts(text, result.UnknownSpans));
        Assert.Empty(result.FailedBlocks);
    }

    [Fact]
    public async Task Hallucinated_assignment_keys_are_invalid_and_trigger_a_retry()
    {
        string[] sentences = Enumerable
            .Range(0, 10)
            .Select(index => "\"Line " + index + ",\" said Alice.")
            .ToArray();
        string[] utterances = Enumerable
            .Range(0, 10)
            .Select(index => "\"Line " + index + ",\"")
            .ToArray();
        string text = string.Join(" ", sentences);
        int calls = 0;
        var wire = new StageOneWire(lines =>
        {
            calls++;
            Dictionary<string, string> assignments = sentences
                .Take(calls == 1 ? 8 : 10)
                .ToDictionary(sentence => KeyFor(lines, sentence), _ => "S1");
            if (calls == 1)
            {
                assignments["zzzz"] = "S1";
                assignments["zzzy"] = "S1";
            }

            return Reply([new ScriptedSpeaker("S1", "Alice", "female")], assignments);
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Equal(2, calls);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(utterances, SpanTexts(text, alice.Spans));
        Assert.Empty(result.UnknownSpans);
        Assert.Empty(result.FailedBlocks);
    }

    [Fact]
    public async Task A_key_assigned_to_an_undeclared_code_does_not_cover_the_line()
    {
        string[] sentences = Enumerable
            .Range(0, 20)
            .Select(index => "\"Line " + index + ",\" said Alice.")
            .ToArray();
        string[] utterances = Enumerable
            .Range(0, 20)
            .Select(index => "\"Line " + index + ",\"")
            .ToArray();
        string text = string.Join(" ", sentences);
        int calls = 0;
        var wire = new StageOneWire(lines =>
        {
            calls++;
            Dictionary<string, string> assignments;
            if (calls == 1)
            {
                assignments = sentences
                    .Take(9)
                    .ToDictionary(sentence => KeyFor(lines, sentence), _ => "S1");
                assignments[KeyFor(lines, sentences[9])] = "S99";
            }
            else
            {
                assignments = sentences.ToDictionary(sentence => KeyFor(lines, sentence), _ => "S1");
            }

            return Reply([new ScriptedSpeaker("S1", "Alice", "female")], assignments);
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Equal(2, calls);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(utterances, SpanTexts(text, alice.Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Truncated_block_is_retried_with_the_same_prompt_then_contained_as_failed()
    {
        string[] firstLines = Enumerable
            .Range(0, 40)
            .Select(index => "\"Line " + index + ",\" said Alice.")
            .ToArray();
        string[] firstUtterances = Enumerable
            .Range(0, 40)
            .Select(index => "\"Line " + index + ",\"")
            .ToArray();
        string firstChapter = string.Join(" ", firstLines);
        const string secondLine = "\"Welcome,\" said Corin.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text.Contains("Line 0,", StringComparison.Ordinal))
            ? Reply(
                [new ScriptedSpeaker("S1", "Alice", "female")],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, firstLines[0])] = "S1",
                    [KeyFor(lines, firstLines[1])] = "S1",
                })
            : Reply(
                [new ScriptedSpeaker("S1", "Corin", "male")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, firstChapter), new Chapter(1, secondLine)],
                Options(wire.AppDirectory));

        string[] blockPrompts = [.. wire.UserPrompts.Where(
            prompt => prompt.Contains("Line 0,", StringComparison.Ordinal))];
        Assert.Equal(2, blockPrompts.Length);
        Assert.Equal(blockPrompts[0], blockPrompts[1]);
        Assert.Equal(new FailedAnalysisBlock(0, 0), Assert.Single(result.FailedBlocks));
        CharacterReview corin = Assert.Single(result.Characters);
        Assert.Equal(["\"Welcome,\""], SpanTexts(secondLine, corin.Spans));
        Assert.Equal(firstUtterances, SpanTexts(firstChapter, result.UnknownSpans));
    }

    [Fact]
    public async Task A_reply_below_ninety_percent_valid_codes_is_retried_and_a_valid_retry_is_accepted()
    {
        string[] sentences = Enumerable
            .Range(0, 10)
            .Select(index => "\"Line " + index + ",\" said Alice.")
            .ToArray();
        string[] utterances = Enumerable
            .Range(0, 10)
            .Select(index => "\"Line " + index + ",\"")
            .ToArray();
        string text = string.Join(" ", sentences);
        int calls = 0;
        var wire = new StageOneWire(lines =>
        {
            calls++;
            Dictionary<string, string> assignments = sentences.ToDictionary(
                sentence => KeyFor(lines, sentence),
                _ => "S1");
            if (calls == 1)
            {
                assignments[KeyFor(lines, sentences[8])] = "S9";
                assignments[KeyFor(lines, sentences[9])] = "S9";
            }

            return Reply([new ScriptedSpeaker("S1", "Alice", "female")], assignments);
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Equal(2, calls);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(utterances, SpanTexts(text, alice.Spans));
        Assert.Empty(result.UnknownSpans);
        Assert.Empty(result.FailedBlocks);
    }

    [Fact]
    public async Task Malformed_json_is_retried_and_a_valid_reply_is_accepted()
    {
        const string line = "\"Hello,\" said Alice.";
        int calls = 0;
        var wire = new StageOneWire(lines =>
        {
            calls++;
            return calls == 1
                ? "{ not json"
                : Reply(
                    [new ScriptedSpeaker("S1", "Alice", "female")],
                    new Dictionary<string, string> { [OnlyKey(lines)] = "S1" });
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory));

        Assert.Equal(2, calls);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(["\"Hello,\""], SpanTexts(line, alice.Spans));
        Assert.Empty(result.FailedBlocks);
    }

    [Fact]
    public async Task An_all_U_block_beside_an_attributed_chapter_succeeds_with_unknown_spans()
    {
        const string unknownLine = "\"Who spoke?\" the voice asked.";
        const string spokenLine = "\"Welcome,\" said Corin.";
        var wire = new StageOneWire(lines => lines.Any(
            line => line.Text.Contains("Who spoke?", StringComparison.Ordinal))
            ? Reply(
                [new ScriptedSpeaker("S1", "Unknown", "unknown")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "U" })
            : Reply(
                [new ScriptedSpeaker("S1", "Corin", "male")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, unknownLine), new Chapter(1, spokenLine)],
                Options(wire.AppDirectory));

        CharacterReview corin = Assert.Single(result.Characters);
        Assert.Equal(["\"Welcome,\""], SpanTexts(spokenLine, corin.Spans));
        Assert.Equal(["\"Who spoke?\""], SpanTexts(unknownLine, result.UnknownSpans));
        Assert.Empty(result.FailedBlocks);
    }

    [Fact]
    public async Task All_terminal_entries_fail_blocks_without_aborting_the_wave()
    {
        const string first = "\"One,\" said Alice.";
        const string second = "\"Two,\" said Corin.";
        int retries = 0;
        var wire = new StageOneWire(_ => throw new InvalidOperationException("No prompt expected."))
        {
            ForcedStatus = HttpStatusCode.Unauthorized,
            RetryDelay = (_, _) =>
            {
                if (Interlocked.Increment(ref retries) > 2)
                {
                    throw new InvalidOperationException("Terminal entries were retried.");
                }

                return Task.CompletedTask;
            },
        };

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, first), new Chapter(1, second)],
                Options(wire.AppDirectory));

        Assert.Empty(result.Characters);
        Assert.Equal(
            [new FailedAnalysisBlock(0, 0), new FailedAnalysisBlock(1, 1)],
            result.FailedBlocks);
        Assert.Equal(
            ["\"One,\"", "\"Two,\""],
            SpanTexts(
                new Dictionary<int, string> { [0] = first, [1] = second },
                result.UnknownSpans));
        Assert.Equal(0, retries);
    }

    [Fact]
    public async Task Runner_plans_blocks_against_the_wire_max_input_tokens()
    {
        Chapter chapter = new(0, LongChapter(0));
        IReadOnlyList<ChapterBlock> small = ChapterBlockPlanner.Plan([chapter], 5000);
        IReadOnlyList<ChapterBlock> normal = ChapterBlockPlanner.Plan([chapter]);
        Assert.True(small.Count > normal.Count);
        var wire = new StageOneWire(lines => AlternatingReply(
            lines,
            new ScriptedSpeaker("S1", "Grant", "male"),
            new ScriptedSpeaker("S2", "Vora", "female")))
        {
            MaxInputTokens = 5000,
        };

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([chapter], Options(wire.AppDirectory, 8));

        Assert.Equal(small.Count, PromptsForChapter(wire.UserPrompts, 0).Length);
    }

    [Fact]
    public async Task Cancellation_propagates_instead_of_becoming_an_analysis_failure()
    {
        const string first = "\"One,\" said Alice.";
        const string second = "\"Two,\" said Corin.";
        using var cancellation = new CancellationTokenSource();
        var wire = new StageOneWire(lines =>
        {
            cancellation.Cancel();
            return Reply(
                [new ScriptedSpeaker("S1", "Alice", "female")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" });
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new OnlineAnalysisRunner(wire.ClientFactory)
                .AnalyzeAsync(
                    [new Chapter(0, first), new Chapter(1, second)],
                    Options(wire.AppDirectory),
                    cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task AnalyzeOnline_commits_a_failed_block_alongside_a_successful_chapter()
    {
        string[] firstLines =
        [
            "\"One,\" said Alice.",
            "\"Two,\" said Alice.",
            "\"Three,\" said Alice.",
            "\"Four,\" said Alice.",
        ];
        const string secondLine = "\"Welcome,\" said Corin.";
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-failed-block");
        string epub = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "One", firstLines)
            .AddChapterParagraphs("Text/ch02.xhtml", "Two", [secondLine])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "failed-block.epub");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot);
        workflow.Import(epub);
        var wire = new StageOneWire(lines => lines.Any(
            line => line.Text.Contains("One,", StringComparison.Ordinal))
            ? Reply(
                [new ScriptedSpeaker("S1", "Alice", "female")],
                new Dictionary<string, string> { [KeyFor(lines, firstLines[0])] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Corin", "male")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        File.WriteAllText(
            Path.Combine(wire.AppDirectory, ".env"),
            """{"name":"primary","type":"openai","url":"https://llm.example.com/v1","key":"secret","model":"model-x","max_input_tokens":16000,"max_output_tokens":8000}""" + "\n");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = workflow.AnalyzeOnline(runner, Options(wire.AppDirectory, 1));

        IReadOnlyList<Chapter> chapters = workflow.ReadSnapshot().Import!.IncludedChapters;
        Chapter first = chapters.Single(chapter => chapter.SpineIndex == 0);
        Chapter second = chapters.Single(chapter => chapter.SpineIndex == 1);
        Assert.Equal(new FailedAnalysisBlock(0, 0), Assert.Single(result.FailedBlocks));
        CharacterReview corin = Assert.Single(result.Characters);
        Assert.Equal(["\"Welcome,\""], SpanTexts(second.Text, corin.Spans));
        Assert.Equal(
            ["\"One,\"", "\"Two,\"", "\"Three,\"", "\"Four,\""],
            SpanTexts(first.Text, result.UnknownSpans));
    }

    [Fact]
    public async Task Stage_one_runs_a_13_chapter_book_in_seed_eight_and_remainder_waves_behind_a_barrier()
    {
        const int seedChapters = 4;
        const int chapterCount = 13;
        const int middleWaveEnd = 12;
        Chapter[] chapters = Enumerable
            .Range(0, chapterCount)
            .Select(index => new Chapter(index, ChapterLine(index)))
            .ToArray();
        int seedCompleted = 0;
        int middleCompleted = 0;
        int laterWaveStartedEarly = 0;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.BeforeRespond = lines =>
        {
            int index = ChapterIndexOf(lines);
            if (index >= seedChapters && Volatile.Read(ref seedCompleted) != seedChapters)
            {
                Volatile.Write(ref laterWaveStartedEarly, 1);
            }

            if (index >= middleWaveEnd
                && Volatile.Read(ref middleCompleted) != middleWaveEnd - seedChapters)
            {
                Volatile.Write(ref laterWaveStartedEarly, 1);
            }

            return Task.CompletedTask;
        };
        wire.AfterRespond = lines =>
        {
            int index = ChapterIndexOf(lines);
            if (index < seedChapters)
            {
                Interlocked.Increment(ref seedCompleted);
            }
            else if (index < middleWaveEnd)
            {
                Interlocked.Increment(ref middleCompleted);
            }
        };

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        Assert.Equal(0, Volatile.Read(ref laterWaveStartedEarly));
        Assert.Equal(chapterCount, wire.UserPrompts.Count);
        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal(chapterCount, mara.PassageCount);
    }

    [Theory]
    [InlineData(4, new[] { 0 })]
    [InlineData(5, new[] { 0, 4 })]
    [InlineData(12, new[] { 0, 4 })]
    [InlineData(13, new[] { 0, 4, 12 })]
    public async Task Chapter_waves_are_a_four_chapter_seed_then_eight_chapter_waves(
        int chapterCount,
        int[] waveStarts)
    {
        Chapter[] chapters = Enumerable
            .Range(0, chapterCount)
            .Select(index => new Chapter(index, ChapterText(index, "W" + index)))
            .ToArray();
        var wire = new StageOneWire(lines => SingleSpeakerReply(
            lines,
            "W" + ChapterIndexOf(lines),
            ChapterIndexOf(lines) % 2 == 0 ? "female" : "male"));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        Assert.Equal(chapterCount, wire.UserPrompts.Count);
        for (int index = 0; index < chapterCount; index++)
        {
            int waveStart = waveStarts.Last(start => start <= index);
            string prompt = Assert.Single(PromptsForChapter(wire.UserPrompts, index));
            HashSet<string> known =
                [.. CastLines(prompt, "known_cast").Select(line => line[2..line.IndexOf(',', StringComparison.Ordinal)])];
            HashSet<string> expected =
                [.. Enumerable.Range(0, waveStart).Select(prior => "W" + prior)];
            Assert.True(
                known.SetEquals(expected),
                "Chapter " + index + " known cast was [" + string.Join(", ", known.Order(StringComparer.Ordinal))
                + "], expected [" + string.Join(", ", expected.Order(StringComparer.Ordinal)) + "].");
        }
    }

    [Fact]
    public async Task Stage_one_runs_chapter_requests_in_parallel_within_the_concurrency_cap()
    {
        const int chapterCount = 4;
        Chapter[] chapters = Enumerable
            .Range(0, chapterCount)
            .Select(index => new Chapter(index, ChapterLine(index)))
            .ToArray();
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0;
        int peak = 0;
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.BeforeRespond = async _ =>
        {
            int current = Interlocked.Increment(ref inFlight);
            int seen = Volatile.Read(ref peak);
            while (current > seen)
            {
                int prior = Interlocked.CompareExchange(ref peak, current, seen);
                if (prior == seen)
                {
                    break;
                }

                seen = prior;
            }

            if (current == 2)
            {
                bothStarted.TrySetResult();
            }

            await release.Task.ConfigureAwait(false);
            Interlocked.Decrement(ref inFlight);
        };

        Task<AnalysisResult> analysis = new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 2));
        bool started = await Task
            .WhenAny(bothStarted.Task, Task.Delay(TimeSpan.FromSeconds(10))) == bothStarted.Task;
        release.TrySetResult();
        AnalysisResult result = await analysis;

        Assert.True(started, "Two chapter requests never ran concurrently.");
        Assert.Equal(2, Volatile.Read(ref peak));
        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal(chapterCount, mara.PassageCount);
    }

    [Fact]
    public async Task Stage_one_progress_reports_completed_blocks_and_chapters()
    {
        const int chapterCount = 32;
        Chapter[] chapters = Enumerable
            .Range(0, chapterCount)
            .Select(index => new Chapter(index, ChapterLine(index)))
            .ToArray();
        var progress = new RecordingProgress();
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8), progress);

        WorkerProtocol.AnalysisProgress[] reports = progress.Snapshot();
        Assert.NotEmpty(reports);
        (int Blocks, int Chapters)[] parsed = reports
            .Select(report =>
            {
                Match match = Regex.Match(
                    report.Stage,
                    @"^stage 1 (\d+)/(\d+) blocks, (\d+)/(\d+) chapters$",
                    RegexOptions.CultureInvariant);
                Assert.True(match.Success, report.Stage);
                Assert.Equal(chapterCount.ToString(CultureInfo.InvariantCulture), match.Groups[2].Value);
                Assert.Equal(chapterCount.ToString(CultureInfo.InvariantCulture), match.Groups[4].Value);
                return (
                    Blocks: int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                    Chapters: int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
            })
            .ToArray();
        Assert.Contains(parsed, entry => entry.Blocks is > 0 and < chapterCount && entry.Chapters < chapterCount);
        Assert.Equal((chapterCount, chapterCount), parsed[^1]);
        Assert.Equal(100, reports[^1].Percent);
        Assert.All(reports, report => Assert.InRange(report.Percent, 0, 100));
    }

    [Fact]
    public async Task Completion_order_does_not_change_row_or_span_order()
    {
        const string firstLine = "\"One,\" said Mara.";
        const string firstUnknown = "\"Who goes?\" a voice asked.";
        const string secondLine = "\"Two,\" said Mara.";
        const string secondUnknown = "\"Halt,\" another called.";
        string firstText = firstLine + " " + firstUnknown;
        string secondText = secondLine + " " + secondUnknown;
        string[] texts = [firstText, secondText];
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int responseOrder = 0;
        int firstOrder = 0;
        int secondOrder = 0;
        var progress = new RecordingProgress(report =>
        {
            if (report.Stage.Contains(" 1/2 chapters", StringComparison.Ordinal))
            {
                firstGate.TrySetResult();
            }
        });
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == firstLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Mara", "female")],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, firstLine)] = "S1",
                    [KeyFor(lines, firstUnknown)] = "U",
                })
            : Reply(
                [new ScriptedSpeaker("S1", "Mara", "female")],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, secondLine)] = "S1",
                    [KeyFor(lines, secondUnknown)] = "U",
                }));
        wire.BeforeRespond = async lines =>
        {
            if (lines.Any(line => line.Text == firstLine))
            {
                await firstGate.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
        };
        wire.AfterRespond = lines =>
        {
            int order = Interlocked.Increment(ref responseOrder);
            if (lines.Any(line => line.Text == firstLine))
            {
                Volatile.Write(ref firstOrder, order);
            }
            else
            {
                Volatile.Write(ref secondOrder, order);
            }
        };

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, firstText), new Chapter(1, secondText)],
                Options(wire.AppDirectory, 2),
                progress);

        Assert.Equal(1, Volatile.Read(ref secondOrder));
        Assert.Equal(2, Volatile.Read(ref firstOrder));
        CharacterReview row = Assert.Single(result.Characters);
        Assert.Equal("Mara", row.DisplayName);
        Assert.Equal(
            ["\"One,\"", "\"Two,\""],
            SpanTexts(new Dictionary<int, string> { [0] = firstText, [1] = secondText }, row.Spans));
        Assert.Equal(
            ["\"Who goes?\"", "\"Halt,\""],
            result.UnknownSpans.Select(span => SpanText(texts[span.SpineIndex], span)));
    }

    [Fact]
    public async Task Seed_wave_prompts_have_no_cast_blocks_and_later_waves_have_both()
    {
        const int seedChapters = 4;
        const int chapterCount = 32;
        Chapter[] chapters = Enumerable
            .Range(0, chapterCount)
            .Select(index => new Chapter(index, ChapterLine(index)))
            .ToArray();
        var wire = new StageOneWire(lines => SingleSpeakerReply(lines, "Mara", "female"));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal(chapterCount, mara.PassageCount);
        string[] prompts = [.. wire.UserPrompts];
        Assert.Equal(chapterCount, prompts.Length);
        foreach (string prompt in prompts)
        {
            if (PromptChapterIndex(prompt) < seedChapters)
            {
                Assert.Null(Section(prompt, "known_cast"));
                Assert.Null(Section(prompt, "recent_cast"));
            }
            else
            {
                Assert.NotNull(Section(prompt, "known_cast"));
                Assert.NotNull(Section(prompt, "recent_cast"));
            }
        }
    }

    [Fact]
    public async Task Known_cast_ranks_distinct_blocks_before_passages_and_renders_proper_aliases()
    {
        Chapter[] chapters = Enumerable.Range(0, 17)
            .Select(index => new Chapter(index, index switch
            {
                5 or 6 or 7 or 8 => ChapterText(index, "Beta", 5),
                9 => ChapterText(index, "System"),
                11 => ChapterText(index, "the guard", 2),
                _ => ChapterText(index, index switch
                {
                    0 or 1 or 2 or 3 or 4 => "Alpha",
                    10 => "Protagonist",
                    12 => "Gamma",
                    13 => "Delta",
                    14 => "Epsilon",
                    15 => "Zeta",
                    _ => "WaveTwo",
                }),
            }))
            .ToArray();
        var wire = new StageOneWire(lines => ChapterIndexOf(lines) switch
        {
            0 => Reply(
                [
                    new ScriptedSpeaker(
                        "S1",
                        "Alpha",
                        "female",
                        Aliases:
                        [
                            "Rival",
                            "Grant's wife",
                            "Kora",
                            "Void Princess",
                            "K",
                            "K2",
                        ]),
                    new ScriptedSpeaker("S2", "Rival", "male"),
                ],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }),
            1 or 2 or 3 or 4 => SingleSpeakerReply(lines, "Alpha", "female"),
            5 or 6 or 7 or 8 => SingleSpeakerReply(lines, "Beta", "male"),
            9 => SingleSpeakerReply(lines, "System", "female"),
            10 => SingleSpeakerReply(lines, "Protagonist", "unknown"),
            11 => SingleSpeakerReply(lines, "the guard", "unknown"),
            12 => SingleSpeakerReply(lines, "Gamma", "female"),
            13 => SingleSpeakerReply(lines, "Delta", "male"),
            14 => SingleSpeakerReply(lines, "Epsilon", "female"),
            15 => SingleSpeakerReply(lines, "Zeta", "male"),
            _ => SingleSpeakerReply(lines, "WaveTwo", "male"),
        });

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string prompt = Assert.Single(PromptsForChapter(wire.UserPrompts, 12));
        string[] known = CastLines(prompt, "known_cast");
        Assert.NotEmpty(known);
        Assert.Equal("* Alpha, female (aliases: Kora, Void Princess, K)", known[0]);
        Assert.Equal("* Beta, male", known[1]);
        Assert.DoesNotContain(known, line => line.StartsWith("* System,", StringComparison.Ordinal));
        Assert.DoesNotContain(known, line => line.StartsWith("* Protagonist,", StringComparison.Ordinal));
        Assert.DoesNotContain(known, line => line.StartsWith("* the guard,", StringComparison.Ordinal));
        Assert.All(known, line => Assert.True(
            line.IndexOf("(aliases:", StringComparison.Ordinal) < 0
                || line[(line.IndexOf("(aliases:", StringComparison.Ordinal) + 10)..]
                    .TrimEnd(')')
                    .Split(',', StringSplitOptions.RemoveEmptyEntries).Length <= 3,
            line));
    }

    [Fact]
    public async Task Known_cast_caps_at_forty_lines()
    {
        const int chaptersBeforePrompt = 20;
        Chapter[] chapters = Enumerable.Range(0, chaptersBeforePrompt + 1)
            .Select(index => new Chapter(index, index < chaptersBeforePrompt
                ? string.Join(
                    " ",
                    Enumerable.Range(0, 3).Select(slot =>
                        "\"Chapter " + index + " line " + slot + ",\" said Name"
                        + index.ToString("00", CultureInfo.InvariantCulture)
                        + (char)('A' + slot)
                        + "."))
                : ChapterText(index, "WaveTwo")))
            .ToArray();
        var wire = new StageOneWire(lines => ChapterIndexOf(lines) < chaptersBeforePrompt
            ? SequentialReply(
                lines,
                new ScriptedSpeaker("S1", "Name" + ChapterIndexOf(lines).ToString("00", CultureInfo.InvariantCulture) + "A", "male"),
                new ScriptedSpeaker("S2", "Name" + ChapterIndexOf(lines).ToString("00", CultureInfo.InvariantCulture) + "B", "female"),
                new ScriptedSpeaker("S3", "Name" + ChapterIndexOf(lines).ToString("00", CultureInfo.InvariantCulture) + "C", "male"))
            : SingleSpeakerReply(lines, "WaveTwo", "male"));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string prompt = Assert.Single(PromptsForChapter(wire.UserPrompts, chaptersBeforePrompt));
        string[] known = CastLines(prompt, "known_cast");
        Assert.Equal(40, known.Length);
        Assert.All(known, line => Assert.StartsWith("* Name", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Known_cast_is_cumulative_across_waves()
    {
        const int chapterCount = 48;
        Chapter[] chapters = Enumerable.Range(0, chapterCount)
            .Select(index => new Chapter(index, ChapterText(index, "Wave" + index)))
            .ToArray();
        var wire = new StageOneWire(lines => SingleSpeakerReply(
            lines,
            "Wave" + ChapterIndexOf(lines),
            ChapterIndexOf(lines) % 2 == 0 ? "female" : "male"));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string waveTwo = Assert.Single(PromptsForChapter(wire.UserPrompts, 4));
        string waveThree = Assert.Single(PromptsForChapter(wire.UserPrompts, 12));
        Assert.Contains(CastLines(waveTwo, "known_cast"), line => line.StartsWith("* Wave0,", StringComparison.Ordinal));
        Assert.Contains(CastLines(waveThree, "known_cast"), line => line.StartsWith("* Wave0,", StringComparison.Ordinal));
        Assert.Contains(CastLines(waveThree, "known_cast"), line => line.StartsWith("* Wave4,", StringComparison.Ordinal));
    }

    [Fact]
    public void Recent_cast_falls_back_to_the_last_block_with_a_usable_speaker()
    {
        ChapterBlock first = new(
            0,
            0,
            [
                new KeyedSentence("\"One,\" Mara said.", new SourceSpan(0, 0, 20), "a1"),
                new KeyedSentence("\"Two,\" Mara said.", new SourceSpan(0, 21, 41), "a2"),
            ],
            0,
            []);
        ChapterBlock second = new(
            1,
            0,
            [new KeyedSentence("\"Onward,\" the protagonist said.", new SourceSpan(0, 42, 75), "b1")],
            2,
            []);
        var replies = new Dictionary<int, StageOneResult>
        {
            [0] = new(
                [new StageOneSpeaker("S1", "Mara", [], "female", false)],
                new Dictionary<string, string> { ["a1"] = "S1", ["a2"] = "S1" }),
            [1] = new(
                [new StageOneSpeaker("S1", "Protagonist", [], "unknown", false)],
                new Dictionary<string, string> { ["b1"] = "S1" }),
        };

        IReadOnlyList<StageOneCastSpeaker> recent = StageOneCast.BuildRecentCast(
            [new StageOneChapterCast(0, [first, second], replies, new HashSet<int>())]);

        StageOneCastSpeaker speaker = Assert.Single(recent);
        Assert.Equal("Mara", speaker.Name);
        Assert.Equal("female", speaker.Gender);
    }

    [Fact]
    public async Task Recent_cast_comes_from_the_previous_wave_highest_chapter()
    {
        const int seedChapters = 4;
        string[] lastChapterLines =
        [
            "\"Chapter 3 one,\" said First.",
            "\"Two,\" said Second.",
            "\"Three,\" said Third.",
            "\"Four,\" said Fourth.",
            "\"Five,\" said Fifth.",
            "\"Six,\" said Sixth.",
            "\"Halt,\" the guard said.",
            "\"Chapter 3 system,\" said System.",
            "\"Onward,\" the protagonist said.",
            "\"Who goes?\" a voice asked.",
        ];
        string lastChapterText = string.Join(" ", lastChapterLines);
        Chapter[] chapters = Enumerable.Range(0, seedChapters + 1)
            .Select(index => new Chapter(index, index == seedChapters - 1
                ? lastChapterText
                : ChapterText(index, index < seedChapters ? "Early" + index : "WaveTwo")))
            .ToArray();
        var wire = new StageOneWire(lines =>
        {
            int index = ChapterIndexOf(lines);
            if (index != seedChapters - 1)
            {
                return SingleSpeakerReply(
                    lines,
                    index < seedChapters ? "Early" + index : "WaveTwo",
                    "male");
            }

            ScriptedSpeaker[] speakers =
            [
                new("S1", "First", "male"),
                new("S2", "Second", "female"),
                new("S3", "Third", "male"),
                new("S4", "Fourth", "female"),
                new("S5", "Fifth", "male"),
                new("S6", "Sixth", "female"),
                new("S7", "the guard", "unknown"),
                new("S8", "System", "female"),
                new("S9", "Protagonist", "unknown"),
            ];
            Dictionary<string, string> assignments = [];
            for (int position = 0; position < speakers.Length; position++)
            {
                assignments[KeyFor(lines, lastChapterLines[position])] = speakers[position].Id;
            }

            assignments[KeyFor(lines, lastChapterLines[^1])] = "U";
            return Reply(speakers, assignments);
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string prompt = Assert.Single(PromptsForChapter(wire.UserPrompts, seedChapters));
        string[] recent = CastLines(prompt, "recent_cast");
        Assert.Equal(
            ["* Sixth, female", "* Fifth, male", "* Fourth, female", "* Third, male", "* Second, female"],
            recent);
        Assert.DoesNotContain(recent, line => line.Contains("aliases:", StringComparison.Ordinal));
        CharacterReview waveTwo = result.Characters.Single(character => character.DisplayName == "WaveTwo");
        Assert.Equal(1, waveTwo.PassageCount);
    }

    [Fact]
    public async Task Recent_cast_walks_back_past_empty_failed_and_system_only_chapters()
    {
        const int seedChapters = 4;
        Chapter[] chapters = Enumerable.Range(0, seedChapters + 1)
            .Select(index => new Chapter(index, index switch
            {
                0 => "\"Chapter 0 line 0,\" said TwelveA. \"Chapter 0 line 1,\" said TwelveB.",
                1 => ChapterText(index, "System"),
                2 => ChapterText(index, "Failed"),
                3 => "The wind moved through chapter three.",
                _ => ChapterText(index, index < seedChapters ? "Early" + index : "WaveTwo"),
            }))
            .ToArray();
        var wire = new StageOneWire(lines => ChapterIndexOf(lines) switch
        {
            0 => SequentialReply(
                lines,
                new ScriptedSpeaker("S1", "TwelveA", "male"),
                new ScriptedSpeaker("S2", "TwelveB", "female")),
            1 => SingleSpeakerReply(lines, "System", "female"),
            2 => "{ not json",
            4 => SingleSpeakerReply(lines, "WaveTwo", "male"),
            _ => SingleSpeakerReply(lines, "Early" + ChapterIndexOf(lines), "unknown"),
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string prompt = Assert.Single(PromptsForChapter(wire.UserPrompts, seedChapters));
        Assert.Equal(
            ["* TwelveB, female", "* TwelveA, male"],
            CastLines(prompt, "recent_cast"));
        Assert.Contains(result.Characters, character => character.DisplayName == "WaveTwo");
    }

    [Fact]
    public async Task Recent_cast_is_omitted_without_a_previous_non_system_speaker()
    {
        const int seedChapters = 4;
        Chapter[] chapters = Enumerable.Range(0, seedChapters + 1)
            .Select(index => new Chapter(index, index < seedChapters
                ? "The wind moved through chapter " + index + "."
                : ChapterText(index, "WaveTwo")))
            .ToArray();
        var wire = new StageOneWire(lines => SingleSpeakerReply(lines, "WaveTwo", "male"));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string prompt = Assert.Single(PromptsForChapter(wire.UserPrompts, seedChapters));
        Assert.Null(Section(prompt, "known_cast"));
        Assert.Null(Section(prompt, "recent_cast"));
        Assert.Contains(result.Characters, character => character.DisplayName == "WaveTwo");
    }

    [Fact]
    public async Task Later_sub_blocks_of_a_chapter_have_no_recent_cast()
    {
        const int seedChapters = 4;
        const int hugeChapterIndex = seedChapters;
        string hugeChapter = string.Join(
            " ",
            Enumerable.Range(0, 1500).Select(index =>
                "\"Chapter 4 line " + index + ",\" said Sixteen."));
        Chapter[] chapters = Enumerable.Range(0, seedChapters + 1)
            .Select(index => new Chapter(index, index switch
            {
                3 => ChapterText(index, "Three"),
                4 => hugeChapter,
                _ => ChapterText(index, "Early" + index),
            }))
            .ToArray();
        var wire = new StageOneWire(lines => ChapterIndexOf(lines) switch
        {
            3 => SingleSpeakerReply(lines, "Three", "female"),
            4 => SingleSpeakerReply(lines, "Sixteen", "unknown"),
            _ => SingleSpeakerReply(lines, "Early" + ChapterIndexOf(lines), "male"),
        });

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string[] prompts = PromptsForChapter(wire.UserPrompts, hugeChapterIndex);
        Assert.True(prompts.Length >= 2, "The chapter did not split into sub-blocks.");
        Assert.Contains(CastLines(prompts[0], "recent_cast"), line => line.StartsWith("* Three,", StringComparison.Ordinal));
        foreach (string laterPrompt in prompts[1..])
        {
            Assert.Null(Section(laterPrompt, "recent_cast"));
            Assert.NotEmpty(CastLines(laterPrompt, "known_cast"));
        }
    }

    [Fact]
    public async Task Scene_cast_uses_the_previous_sub_block_in_the_same_chapter()
    {
        Chapter chapter = new(0, LongChapter(0));
        var wire = new StageOneWire(lines => SingleSpeakerReply(lines, "Grant", "male"));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([chapter], Options(wire.AppDirectory, 8));

        string[] prompts = PromptsForChapter(wire.UserPrompts, 0);
        Assert.True(prompts.Length >= 2, "The chapter did not split into sub-blocks.");
        Assert.Null(Section(prompts[0], "scene_cast"));
        Assert.Null(Section(prompts[0], "prev"));
        string[] scene = CastLines(prompts[1], "scene_cast");
        Assert.Equal(["* Grant, male"], scene);
        Assert.DoesNotContain(scene, line => line.Contains("aliases:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scene_cast_excludes_system_and_keeps_protagonist_and_bare_role()
    {
        Chapter chapter = new(0, LongChapter(0));
        var wire = new StageOneWire(lines => lines.Any(line => line.Text.Contains("-000", StringComparison.Ordinal))
            ? AlternatingReply(
                lines,
                new ScriptedSpeaker("S1", "Grant", "male"),
                new ScriptedSpeaker("S2", "Protagonist", "unknown"),
                new ScriptedSpeaker("S3", "the guard", "unknown"),
                new ScriptedSpeaker("S4", "System", "female"))
            : SingleSpeakerReply(lines, "Later", "male"));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([chapter], Options(wire.AppDirectory, 8));

        string[] prompts = PromptsForChapter(wire.UserPrompts, 0);
        Assert.True(prompts.Length >= 2, "The chapter did not split into sub-blocks.");
        string[] scene = CastLines(prompts[1], "scene_cast");
        Assert.Equal(3, scene.Length);
        Assert.Contains("* Grant, male", scene);
        Assert.Contains("* Protagonist, unknown", scene);
        Assert.Contains("* the guard, unknown", scene);
        Assert.DoesNotContain(scene, line => line.StartsWith("* System,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scene_cast_omits_when_the_previous_sub_block_has_no_active_speakers()
    {
        Chapter chapter = new(0, LongChapter(0));
        var wire = new StageOneWire(lines => lines.Any(line => line.Text.Contains("-000", StringComparison.Ordinal))
            ? AllUnknownReply(lines)
            : SingleSpeakerReply(lines, "Later", "male"));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([chapter], Options(wire.AppDirectory, 8));

        string[] prompts = PromptsForChapter(wire.UserPrompts, 0);
        Assert.True(prompts.Length >= 2, "The chapter did not split into sub-blocks.");
        Assert.Null(Section(prompts[0], "scene_cast"));
        Assert.Null(Section(prompts[1], "scene_cast"));
        Assert.Contains(result.Characters, character => character.DisplayName == "Later");
    }

    [Fact]
    public async Task Scene_cast_never_crosses_a_chapter()
    {
        Chapter[] chapters = [new(0, LongChapter(0)), new(1, LongChapter(1))];
        var wire = new StageOneWire(lines => ChapterIndexOf(lines) == 0
            ? SingleSpeakerReply(lines, "Leaky", "male")
            : SingleSpeakerReply(lines, "Home", "female"));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory, 8));

        string[] chapterOne = PromptsForChapter(wire.UserPrompts, 1);
        Assert.True(chapterOne.Length >= 2, "The second chapter did not split into sub-blocks.");
        Assert.Null(Section(chapterOne[0], "scene_cast"));
        string[] scene = CastLines(chapterOne[1], "scene_cast");
        Assert.Equal(["* Home, female"], scene);
        Assert.DoesNotContain("Leaky", string.Join("\n", scene), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prev_overlap_is_read_only_and_only_on_later_sub_blocks()
    {
        Chapter chapter = new(0, LongChapter(0));
        var wire = new StageOneWire(lines => AlternatingReply(
            lines,
            new ScriptedSpeaker("S1", "Grant", "male"),
            new ScriptedSpeaker("S2", "Vora", "female")));

        await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([chapter], Options(wire.AppDirectory, 8));

        string[] prompts = PromptsForChapter(wire.UserPrompts, 0);
        Assert.True(prompts.Length >= 2, "The chapter did not split into sub-blocks.");
        Assert.Null(Section(prompts[0], "prev"));
        string previous = Assert.IsType<string>(Section(prompts[1], "prev"));
        Assert.All(
            previous.Split('\n'),
            line => Assert.Contains("Chapter 0-", line, StringComparison.Ordinal));
        HashSet<string> overlapKeys = [.. KeysIn(previous)];
        HashSet<string> assignableKeys = [.. StageOneWire.PromptLines(prompts[1])
            .Where(line => line.Key is not null)
            .Select(line => line.Key!)];
        Assert.Empty(overlapKeys);
        Assert.NotEmpty(assignableKeys);
        Assert.Empty(overlapKeys.Intersect(assignableKeys, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Non_thinking_wire_sends_the_grounded_stage_one_prompt_and_parses_its_reply()
    {
        const string line = "\"Hello,\" said Alice.";
        var wire = new StageOneWire(GroundedReply);

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory));

        string prompt = Assert.Single(wire.UserPrompts);
        Assert.Contains("\"assignments\": [", prompt, StringComparison.Ordinal);
        Assert.Contains("\"t\": \"speech\"", prompt, StringComparison.Ordinal);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
    }

    [Fact]
    public async Task Thinking_wire_sends_the_flat_stage_one_prompt()
    {
        const string line = "\"Hello,\" said Alice.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Alice", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }))
        {
            ReasoningEffort = "high",
        };

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, line)], Options(wire.AppDirectory));

        string prompt = Assert.Single(wire.UserPrompts);
        Assert.Contains("\"assignments\": {", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\"t\": \"speech\"", prompt, StringComparison.Ordinal);
        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
    }

    private static Chapter FixtureChapter(string name)
    {
        string path = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "online-chapters", name);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        return new Chapter(
            root.GetProperty("sourceSpine").GetInt32(),
            root.GetProperty("text").GetString()!,
            root.GetProperty("title").GetString());
    }

    private static string[] SpanTexts(string text, IEnumerable<SourceSpan> spans) =>
        spans.Select(span => SpanText(text, span)).ToArray();

    private static string[] SpanTexts(Dictionary<int, string> texts, IEnumerable<SourceSpan> spans) =>
        spans.Select(span => SpanText(texts[span.SpineIndex], span)).ToArray();

    private static string SpanText(string text, SourceSpan span) =>
        text.Substring(span.CharStart, span.CharEnd - span.CharStart);

    private static string ChapterLine(int index) =>
        "\"Chapter " + index + ",\" said Mara.";

    private static string ChapterText(int index, string speaker, int passages = 1) =>
        string.Join(
            " ",
            Enumerable.Range(0, passages).Select(passage =>
                "\"Chapter " + index + " line " + passage + ",\" said " + speaker + "."));

    private static string LongChapter(int index, int lineCount = 100) =>
        string.Join(
            "\n",
            Enumerable.Range(0, lineCount).Select(line =>
                "\"Chapter " + index + "-" + line.ToString("D3", CultureInfo.InvariantCulture)
                + new string('a', 242) + ".\""));

    private static string AlternatingReply(
        IReadOnlyList<PromptLine> lines,
        params ScriptedSpeaker[] speakers)
    {
        string[] keys = [.. lines.Where(line => line.Key is not null).Select(line => line.Key!)];
        Dictionary<string, string> assignments = [];
        for (int index = 0; index < keys.Length; index++)
        {
            assignments[keys[index]] = speakers[index % speakers.Length].Id;
        }

        return Reply(speakers, assignments);
    }

    private static string GroundedReply(IReadOnlyList<PromptLine> lines) =>
        JsonSerializer.Serialize(new
        {
            speakers = new[]
            {
                new
                {
                    id = "S1",
                    name = "Alice",
                    aliases = Array.Empty<string>(),
                    gender = "female",
                    age = "adult",
                    viewpoint = false,
                    proper = true,
                },
            },
            assignments = lines
                .Where(line => line.Key is not null)
                .Select(line => new { k = line.Key, t = "speech", c = "Alice said", s = "S1" })
                .ToArray(),
        });

    private static string AllUnknownReply(IReadOnlyList<PromptLine> lines) =>
        Reply(
            [new ScriptedSpeaker("S1", "Unknown", "unknown")],
            lines
                .Where(line => line.Key is not null)
                .ToDictionary(line => line.Key!, _ => "U"));

    private static string[] KeysIn(string section) =>
        [.. section.Split('\n')
            .Select(line => Regex.Match(line, @"^\[([0-9a-z]+)\] ", RegexOptions.CultureInvariant))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)];

    private static string SingleSpeakerReply(
        IReadOnlyList<PromptLine> lines,
        string name,
        string gender,
        string[]? aliases = null) =>
        Reply(
            [new ScriptedSpeaker("S1", name, gender, Aliases: aliases)],
            lines
                .Where(line => line.Key is not null)
                .ToDictionary(line => line.Key!, _ => "S1"));

    private static string SequentialReply(
        IReadOnlyList<PromptLine> lines,
        params ScriptedSpeaker[] speakers)
    {
        string[] keys = [.. lines.Where(line => line.Key is not null).Select(line => line.Key!)];
        Assert.Equal(speakers.Length, keys.Length);
        Dictionary<string, string> assignments = [];
        for (int index = 0; index < keys.Length; index++)
        {
            assignments[keys[index]] = speakers[index].Id;
        }

        return Reply(speakers, assignments);
    }

    private static string[] CastLines(string prompt, string tag)
    {
        string? section = Section(prompt, tag);
        return section is null ? [] : section.Split('\n');
    }

    private static string? Section(string prompt, string tag)
    {
        string open = "<" + tag + ">\n";
        int start = prompt.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += open.Length;
        int end = prompt.IndexOf("\n</" + tag + ">", start, StringComparison.Ordinal);
        return end < 0 ? null : prompt[start..end];
    }

    private static string[] PromptsForChapter(IEnumerable<string> prompts, int chapterIndex) =>
        [.. prompts.Where(prompt => PromptChapterIndex(prompt) == chapterIndex)];

    private static int PromptChapterIndex(string prompt) =>
        ChapterIndexOf(StageOneWire.PromptLines(prompt));

    private static int ChapterIndexOf(IReadOnlyList<PromptLine> lines)
    {
        string text = lines.First(
            line => line.Key is not null && line.Text.Contains("Chapter ", StringComparison.Ordinal)).Text;
        int start = text.IndexOf("Chapter ", StringComparison.Ordinal) + "Chapter ".Length;
        int end = start;
        while (end < text.Length && char.IsDigit(text[end]))
        {
            end++;
        }

        return int.Parse(text[start..end], CultureInfo.InvariantCulture);
    }

    private static OnlineAnalysisOptions Options(string appDirectory, int maxConcurrency = 2) =>
        new(appDirectory, maxConcurrency, false);

    private static string KeyFor(IReadOnlyList<PromptLine> lines, string text) =>
        Assert.Single(lines, line => line.Text == text).Key
        ?? throw new InvalidOperationException("The sentence was not keyed: " + text);

    private static string OnlyKey(IReadOnlyList<PromptLine> lines) =>
        Assert.Single(lines, line => line.Key is not null).Key
        ?? throw new InvalidOperationException("The request carried no keyed line.");

    private static string Reply(
        IReadOnlyList<ScriptedSpeaker> speakers,
        IReadOnlyDictionary<string, string> assignments) =>
        JsonSerializer.Serialize(new
        {
            reasoning = (string?)null,
            speakers = speakers.Select(speaker => new
            {
                id = speaker.Id,
                name = speaker.Name,
                aliases = speaker.Aliases ?? Array.Empty<string>(),
                gender = speaker.Gender,
                viewpoint = speaker.Viewpoint,
                proper = speaker.Proper,
            }),
            assignments,
        });

    private static string MatchHigh(IReadOnlyList<ScriptedPair> pairs) =>
        Results(pairs, "match", "high");

    private static string MatchAll(IReadOnlyList<ScriptedPair> pairs) => MatchHigh(pairs);

    private static string NoMatchAll(IReadOnlyList<ScriptedPair> pairs) =>
        Results(pairs, "no_match", "low");

    private static string Results(
        IReadOnlyList<ScriptedPair> pairs,
        string decision,
        string confidence) =>
        JsonSerializer.Serialize(new
        {
            results = pairs.Select(pair => new
            {
                pair_id = pair.PairId,
                decision,
                confidence,
                evidence = (string?)null,
            }),
        });

    private sealed record ScriptedSpeaker(
        string Id,
        string Name,
        string Gender = "unknown",
        string[]? Aliases = null,
        bool Viewpoint = false,
        bool? Proper = null);

    private sealed record ScriptedSide(
        string Name,
        string Gender,
        int Passages,
        string Chapters,
        IReadOnlyList<string> Aliases,
        IReadOnlyList<string> Samples);

    private sealed record ScriptedPair(
        string PairId,
        string Trigger,
        ScriptedSide Left,
        ScriptedSide Right);

    internal sealed record PromptLine(string? Key, string Text);

    private sealed class StageOneWire(Func<IReadOnlyList<PromptLine>, string> respond)
    {
        private static readonly Regex KeyedLine =
            new(@"^\[([0-9a-z]+)\] (.*)$", RegexOptions.CultureInvariant);
        private readonly object _captureGate = new();

        internal string AppDirectory { get; } = WorkPaths.NewCaseDirectory("online-runner");

        internal List<string> SystemPrompts { get; } = [];

        internal List<string> UserPrompts { get; } = [];

        internal List<string> StageTwoSystemPrompts { get; } = [];

        internal List<string> StageTwoPrompts { get; } = [];

        internal List<double?> StageTwoTemperatures { get; } = [];

        internal Func<IReadOnlyList<PromptLine>, Task>? BeforeRespond { get; set; }

        internal Action<IReadOnlyList<PromptLine>>? AfterRespond { get; set; }

        internal Func<IReadOnlyList<ScriptedPair>, string>? RespondStageTwo { get; set; }

        internal HttpStatusCode? ForcedStatus { get; set; }

        internal Func<TimeSpan, CancellationToken, Task>? RetryDelay { get; set; }

        internal int MaxInputTokens { get; set; } = 16000;

        internal string? ReasoningEffort { get; set; }

        internal OnlineWireClient ClientFactory(int cap, string directory)
        {
            var http = new HttpClient(new ChatHandler(SendAsync));
            return new OnlineWireClient(
                http,
                [
                    new OnlineEntry(
                        "primary",
                        "https://llm.example.com/v1",
                        "key",
                        "model-x",
                        MaxInputTokens,
                        8000,
                        null,
                        null,
                        ReasoningEffort),
                ],
                cap,
                directory,
                TimeSpan.FromMinutes(4),
                null,
                RetryDelay);
        }

        private async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (ForcedStatus is { } forcedStatus)
            {
                string error = JsonSerializer.Serialize(new { error = new { message = "forced", code = "forced" } });
                return new HttpResponseMessage(forcedStatus)
                {
                    Content = new StringContent(error, Encoding.UTF8, "application/json"),
                };
            }

            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body);
            string[] messages = document.RootElement
                .GetProperty("messages")
                .EnumerateArray()
                .Select(message => message.GetProperty("content").GetString() ?? "")
                .ToArray();
            string user = messages[^1];
            if (user.Contains("<pairs>", StringComparison.Ordinal))
            {
                double? temperature = document.RootElement.TryGetProperty(
                        "temperature",
                        out JsonElement rawTemperature)
                    && rawTemperature.ValueKind == JsonValueKind.Number
                    ? rawTemperature.GetDouble()
                    : null;
                ScriptedPair[] pairs = ParsePairs(user);
                lock (_captureGate)
                {
                    StageTwoSystemPrompts.Add(messages[0]);
                    StageTwoPrompts.Add(user);
                    StageTwoTemperatures.Add(temperature);
                }

                string stageTwoContent = RespondStageTwo?.Invoke(pairs) ?? "{\"results\":[]}";
                string stageTwoPayload = JsonSerializer.Serialize(
                    new { choices = new[] { new { message = new { content = stageTwoContent } } } });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(stageTwoPayload, Encoding.UTF8, "application/json"),
                };
            }

            lock (_captureGate)
            {
                SystemPrompts.Add(messages[0]);
                UserPrompts.Add(user);
            }

            PromptLine[] lines = PromptLines(user);
            if (BeforeRespond is not null)
            {
                await BeforeRespond(lines).ConfigureAwait(false);
            }

            string content = respond(lines);
            AfterRespond?.Invoke(lines);
            string payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        }

        internal static PromptLine[] PromptLines(string user)
        {
            const string startTag = "<lines>\n";
            int start = user.IndexOf(startTag, StringComparison.Ordinal) + startTag.Length;
            int end = user.IndexOf("\n</lines>", start, StringComparison.Ordinal);
            return user[start..end]
                .Split('\n')
                .Select(line =>
                {
                    Match match = KeyedLine.Match(line);
                    return match.Success
                        ? new PromptLine(match.Groups[1].Value, match.Groups[2].Value)
                        : new PromptLine(null, line);
                })
                .ToArray();
        }

        internal static ScriptedPair[] ParsePairs(string user)
        {
            string pairs = Section(user, "pairs")
                ?? throw new InvalidOperationException("The Stage 2 request carried no <pairs> section.");
            using JsonDocument document = JsonDocument.Parse(pairs);
            return [.. document.RootElement
                .GetProperty("pairs")
                .EnumerateArray()
                .Select(pair => new ScriptedPair(
                    pair.GetProperty("pair_id").GetString() ?? "",
                    pair.GetProperty("trigger").GetString() ?? "",
                    ParseSide(pair.GetProperty("left")),
                    ParseSide(pair.GetProperty("right"))))];
        }

        private static ScriptedSide ParseSide(JsonElement side) => new(
            side.GetProperty("name").GetString() ?? "",
            side.GetProperty("gender").GetString() ?? "unknown",
            side.GetProperty("passages").GetInt32(),
            side.GetProperty("chapters").GetString() ?? "",
            [.. side.GetProperty("aliases").EnumerateArray().Select(alias => alias.GetString() ?? "")],
            [.. side.GetProperty("samples").EnumerateArray().Select(sample => sample.GetString() ?? "")]);
    }

    private sealed class RecordingProgress(Action<WorkerProtocol.AnalysisProgress>? observe = null)
        : IProgress<WorkerProtocol.AnalysisProgress>
    {
        private readonly object _gate = new();
        private readonly List<WorkerProtocol.AnalysisProgress> _reports = [];

        public void Report(WorkerProtocol.AnalysisProgress value)
        {
            lock (_gate)
            {
                _reports.Add(value);
            }

            observe?.Invoke(value);
        }

        internal WorkerProtocol.AnalysisProgress[] Snapshot()
        {
            lock (_gate)
            {
                return [.. _reports];
            }
        }
    }

    private sealed class ChatHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
