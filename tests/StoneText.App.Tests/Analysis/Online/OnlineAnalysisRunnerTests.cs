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
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The live online pipeline at the chapter seam: canned extract, merge, and assign stages
/// yield characters with spans and unknown-span routing, concurrency stays capped, and wire
/// failures name the entry and block.
/// </summary>
public sealed class OnlineAnalysisRunnerTests
{
    [Fact]
    public async Task Merge_reports_per_vote_progress_under_the_stage_cap()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""",
            sendDelayMilliseconds: 100);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        var stages = new List<string>();
        var progress = new Progress<WorkerProtocol.AnalysisProgress>(update =>
        {
            lock (stages)
            {
                stages.Add(update.Stage);
            }
        });

        await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice. \"Hi,\" said Bob.")],
            Options(wire.AppDirectory),
            progress,
            CancellationToken.None);

        List<string> voteLines;
        lock (stages)
        {
            voteLines = stages.Where(stage => stage.StartsWith("merge vote", StringComparison.Ordinal)).ToList();
        }
        Assert.True(voteLines.Count >= 5, $"expected at least 5 merge vote lines, got {voteLines.Count}");
    }

    [Fact]
    public async Task Canned_stages_yield_characters_with_spans_in_review_shape()
    {
        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello Bob,\" said Alice. \"Hi Alice,\" replied Bob.")],
            Options(wire.AppDirectory));

        Assert.Equal(["Alice", "Bob"], result.Characters.Select(character => character.DisplayName).ToArray());
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        Assert.Equal([alice.Spans.Single()], alice.Spans);
        Assert.Equal([bob.Spans.Single()], bob.Spans);
        Assert.Equal(2, alice.PassageCount + bob.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Canned_genders_surface_as_evidence_suggestions()
    {
        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello Bob,\" said Alice. \"Hi Alice,\" replied Bob.")],
            Options(wire.AppDirectory));

        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        Assert.Equal(CastingPreference.Female, alice.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, alice.PreferenceSource);
        Assert.Equal(new Dictionary<string, string> { ["Alice"] = "female" }, alice.GenderTagByOriginalId);
        Assert.Equal(CastingPreference.Male, bob.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, bob.PreferenceSource);
    }

    [Fact]
    public async Task Tag_owns_every_quote_in_its_paragraph()
    {
        const string taggedQuote = "\"A simple spell,\" she said around the grape in her mouth.";
        const string secondQuote = "\"My question?\"";
        string text = taggedQuote + " " + secondQuote;
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Domina","variations":["Domina"],"gender":"female"},{"canonicalName":"Protagonist","variations":["Protagonist"],"gender":"male"}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Domina"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory));

        CharacterReview domina = Assert.Single(result.Characters);
        Assert.Equal("Domina", domina.DisplayName);
        Assert.Equal([taggedQuote, secondQuote], SpanTexts(text, domina.Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Newer_explicit_tag_wins_within_one_paragraph()
    {
        const string firstQuote = "\"Leave us,\" he said.";
        const string secondQuote = "\"Stay,\" she replied.";
        string text = firstQuote + " " + secondQuote;
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Domina","variations":["Domina"],"gender":"female"},{"canonicalName":"Protagonist","variations":["Protagonist"],"gender":"male"}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence == secondQuote ? "Domina" : "Protagonist"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory));

        Assert.Equal(["Domina", "Protagonist"], result.Characters.Select(character => character.DisplayName).ToArray());
        Assert.Equal([secondQuote], SpanTexts(text, result.Characters[0].Spans));
        Assert.Equal([firstQuote], SpanTexts(text, result.Characters[1].Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Continuity_keeps_an_untagged_reply_with_the_current_speaker()
    {
        const string firstQuote = "\"Explain.\"";
        const string reply = "\"What do you need first?\"";
        string text = firstQuote + "\n" + reply;
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Domina","variations":["Domina"],"gender":"female"},{"canonicalName":"Protagonist","variations":["Protagonist"],"gender":"male"}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Domina"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory));

        CharacterReview domina = Assert.Single(result.Characters);
        Assert.Equal("Domina", domina.DisplayName);
        Assert.Equal([firstQuote, reply], SpanTexts(text, domina.Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Merely_mentioned_character_gets_no_review_row()
    {
        const string dialogue = "\"Bob is waiting,\" said Alice.";
        const string mention = "Bob stayed silent.";
        string text = dialogue + " " + mention;
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence == dialogue ? "Alice" : null));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory));

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.Equal([dialogue], SpanTexts(text, alice.Spans));
        SourceSpan unknown = Assert.Single(result.UnknownSpans);
        Assert.Equal(mention, text.Substring(unknown.CharStart, unknown.CharEnd - unknown.CharStart));
    }

    [Fact]
    public async Task Narrator_sentences_land_in_unknown_spans()
    {
        FakeWire wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""",
            assignFactory: FakeWire.FirstAssignmentOnly);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        string text = "\"Hello,\" said Alice. The wind moved through the trees.";
        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.Equal(["\"Hello,\" said Alice."], SpanTexts(text, alice.Spans));
        SourceSpan unknown = Assert.Single(result.UnknownSpans);
        Assert.Equal(
            "The wind moved through the trees.",
            text.Substring(unknown.CharStart, unknown.CharEnd - unknown.CharStart));
    }

    [Fact]
    public async Task Quoteless_paragraph_sentences_render_as_bare_narration_context()
    {
        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        const string narration = "The wind moved through the trees.";
        string text = "\"Hello,\" said Alice.\n" + narration;

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        SourceSpan unknown = Assert.Single(result.UnknownSpans);
        Assert.Equal(narration, text.Substring(unknown.CharStart, unknown.CharEnd - unknown.CharStart));
        string prompt = Assert.Single(wire.AssignPrompts);
        Assert.Contains("(narration) " + narration, prompt, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\[[0-9a-z]{2}\] " + Regex.Escape(narration), prompt);
    }

    [Fact]
    public async Task Non_roster_narrator_code_lands_in_unknown_spans()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"}]}""",
            """{"merges":[]}""",
            assignFactory: user =>
            {
                string[] keys = FakeWire.NumberedKeys(user);
                string code = FakeWire.SpeakerCodes(user)[0];
                return FakeWire.AssignmentsJson(keys
                    .Select((key, index) => (Key: key, Code: index == 1 ? "N" : code))
                    .ToArray());
            });
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        string text = string.Join(
            " ",
            Enumerable.Range(0, 10).Select(index => $"\"Line {index},\" said Alice."));

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal(9, alice.PassageCount);
        SourceSpan unknown = Assert.Single(result.UnknownSpans);
        Assert.Equal(
            "\"Line 1,\" said Alice.",
            text.Substring(unknown.CharStart, unknown.CharEnd - unknown.CharStart));
    }

    [Fact]
    public async Task Paragraph_breaks_split_a_fused_quote_from_its_narration()
    {
        string quote = "\"Six hours. No more.\"";
        string narration = "Simon was half-convinced that the man was a secret Chronomancer of some kind.";
        string text = quote + narration;
        Assert.Single(SentenceSplitter.SplitIntoSentences(text));

        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult plain = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);
        AnalysisResult broken = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text, null, [quote.Length])],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        Assert.Single(plain.Characters);
        CharacterReview quoted = Assert.Single(broken.Characters);
        SourceSpan quoteSpan = Assert.Single(quoted.Spans);
        Assert.Equal(quote, text.Substring(quoteSpan.CharStart, quoteSpan.CharEnd - quoteSpan.CharStart));
        SourceSpan narrationSpan = Assert.Single(broken.UnknownSpans);
        Assert.Equal(narration, text.Substring(narrationSpan.CharStart, narrationSpan.CharEnd - narrationSpan.CharStart));
    }

    [Fact]
    public async Task Pipeline_logs_stage_counts_and_the_run_totals()
    {
        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        using var logs = new LogCapture();

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello Bob,\" said Alice. \"Hi Alice,\" replied Bob.")],
            Options(wire.AppDirectory));

        LogEvent start = Event(logs, LogEventLevel.Information, "pipeline-start");
        Assert.True(Number(start, "Sentences") > 0);
        Assert.Equal(1, Number(start, "ExtractBlocks"));
        Assert.Equal(2, Number(start, "Concurrency"));
        Assert.False(bool.Parse(Text(start, "Streaming")!));

        LogEvent extract = Event(logs, LogEventLevel.Information, "extract-complete");
        Assert.Equal(2, Number(extract, "Characters"));
        Assert.Equal(1, Number(extract, "Blocks"));

        LogEvent merge = Event(logs, LogEventLevel.Information, "merge-complete");
        Assert.Equal(2, Number(merge, "Input"));
        Assert.Equal(2, Number(merge, "Merged"));

        LogEvent assign = Event(logs, LogEventLevel.Information, "assign-complete");
        Assert.Equal(2, Number(assign, "AttributedSentences"));
        Assert.Equal(1, Number(assign, "Blocks"));

        LogEvent complete = Event(logs, LogEventLevel.Information, "pipeline-complete");
        Assert.Equal(2, Number(complete, "Roster"));
        Assert.Equal(2, Number(complete, "AttributedSentences"));
        Assert.Equal(2, Number(complete, "Characters"));
        Assert.Equal(0, Number(complete, "UnknownSpans"));
        Assert.True(Number(complete, "ElapsedMs") >= 0);
        Assert.Empty(logs.AtLevel(LogEventLevel.Warning));
        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.RenderMessage().Contains("key", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Malformed_extract_block_logs_one_warning_naming_the_block()
    {
        var wire = new FakeWire(
            "not json",
            """{"merges":[]}""",
            """{"assignments":{}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        using var logs = new LogCapture();

        await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                Options(wire.AppDirectory)));

        LogEvent warning = Assert.Single(
            logs.AtLevel(LogEventLevel.Warning),
            logEvent => Text(logEvent, "OnlineEvent") == "extract-block-malformed");
        Assert.Equal("extract/block-0", Text(warning, "BlockName"));
    }

    [Fact]
    public async Task Empty_assign_block_logs_one_warning_naming_the_block()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"}]}""",
            """{"merges":[]}""",
            """{"assignments":{}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        using var logs = new LogCapture();

        await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                Options(wire.AppDirectory)));

        LogEvent warning = Assert.Single(
            logs.AtLevel(LogEventLevel.Warning),
            logEvent => Text(logEvent, "OnlineEvent") == "assign-block-empty");
        Assert.Equal("assign/block-0", Text(warning, "BlockName"));
        Assert.True(Number(warning, "SentenceCount") > 0);
    }

    [Fact]
    public async Task Failed_merge_vote_logs_one_warning_with_its_attempt()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""",
            mergeFailures: 1);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        using var logs = new LogCapture();

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice. \"Hi,\" said Bob.")],
            Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        LogEvent warning = Assert.Single(
            logs.AtLevel(LogEventLevel.Warning),
            logEvent => Text(logEvent, "OnlineEvent") == "merge-vote-failed");
        Assert.True(Number(warning, "Attempt") >= 1);
    }

    [Fact]
    public async Task Extract_fans_out_under_cap_while_assign_runs_single_flight()
    {
        // Long paragraphs exceed one extract block, so two extract calls overlap under
        // cap 2; assign blocks run one at a time because the provider serializes calls
        // against the same entry slot queue-side.
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"}]}""",
            """{"merges":[]}""",
            sendDelayMilliseconds: 50);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        string chapterText = string.Join("\n", Enumerable.Range(0, 400).Select(index => $"\"Line {index},\" said Alice. Sentence {index} here with enough words to fill blocks and push the splitter past its budget."));

        await runner.AnalyzeAsync([new Chapter(0, "Text/ch01.xhtml", chapterText)], Options(wire.AppDirectory, maxConcurrency: 2), null, CancellationToken.None);

        Assert.True(wire.MaxInFlight <= 2, $"in-flight max {wire.MaxInFlight} exceeds cap 2");
        Assert.True(wire.ExtractMaxInFlight > 1, $"extract max {wire.ExtractMaxInFlight} shows no block parallelism");
        Assert.Equal(1, wire.AssignMaxInFlight);
    }

    [Fact]
    public async Task Speaker_codes_stay_stable_across_assign_blocks_and_sentence_keys_change_per_block()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        string chapterText = string.Join("\n", Enumerable.Range(0, 400).Select(index => $"\"Line {index},\" said Alice. Sentence {index} here with enough words to fill blocks and push the splitter past its budget."));

        await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", chapterText)],
            Options(wire.AppDirectory, maxConcurrency: 2),
            null,
            CancellationToken.None);

        IReadOnlyList<string> prompts = wire.AssignPrompts;
        Assert.True(prompts.Count >= 2, $"expected at least 2 assign prompts, got {prompts.Count}");
        string firstCodes = SpeakerCodeSection(prompts[0]);
        Assert.All(prompts, prompt => Assert.Equal(firstCodes, SpeakerCodeSection(prompt)));
        Assert.NotEqual(NumberedSection(prompts[0]), NumberedSection(prompts[1]));
    }

    private static string SpeakerCodeSection(string prompt) =>
        prompt[
            (prompt.IndexOf("<speaker_codes>\n", StringComparison.Ordinal) + "<speaker_codes>\n".Length)
            ..prompt.IndexOf("\n</speaker_codes>", StringComparison.Ordinal)];

    private static string NumberedSection(string prompt) =>
        prompt[
            (prompt.IndexOf("<numbered_paragraphs>\n", StringComparison.Ordinal)
                + "<numbered_paragraphs>\n".Length)
            ..prompt.IndexOf("\n</numbered_paragraphs>", StringComparison.Ordinal)];

    [Fact]
    public async Task Wire_exhaustion_propagates_naming_entry_and_block()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.InternalServerError, "{}"));
        using var http = new HttpClient(handler);
        string appDirectory = WorkPaths.NewCaseDirectory("online-runner-exhaustion");
        var entries = new[] { new OnlineEntry("primary", "https://llm.example.com/v1", "key", "model-x", 16000, 8000, null, null) };
        var runner = new OnlineAnalysisRunner((cap, directory) => new OnlineWireClient(http, entries, cap, directory));

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                new OnlineAnalysisOptions(appDirectory, 2, false),
                null,
                CancellationToken.None));

        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains("extract/block-0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_roster_throws_naming_the_block()
    {
        FakeWire wire = new FakeWire(
            """{"characters":[]}""",
            """{"merges":[]}""",
            """{"assignments":{}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                Options(wire.AppDirectory),
                null,
                CancellationToken.None));

        Assert.Contains("extract/block-0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zero_attributed_sentences_throw_naming_the_assign_block()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"}]}""",
            """{"merges":[]}""",
            """{"assignments":{}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                Options(wire.AppDirectory),
                null,
                CancellationToken.None));

        Assert.Equal(
            "Online analysis attributed no sentences to any character starting at 'assign/block-0'.",
            failure.Message);
        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
    }

    [Fact]
    public async Task Duplicate_canonical_names_across_extract_blocks_yield_one_review_row()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice","Al"],"gender":"female"}]}""",
            """{"merges":[]}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        string chapterText = string.Join(
            "\n",
            Enumerable.Range(0, 600).Select(index => $"\"Line {index},\" said Alice. Sentence {index} carries enough words to push the extract stage past its block budget."));

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", chapterText)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.NotEmpty(alice.Spans);
    }

    [Fact]
    public async Task Numbered_canonical_splits_collapse_to_one_roster_identity()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Domina_1","variations":["Domina_1","Domina"],"gender":"female"},{"canonicalName":"Domina_2","variations":["Domina_2","Domina"],"gender":"female"}]}""",
            """{"merges":[]}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Explain.\" Domina folded her arms. \"What do you need first?\"")],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview domina = Assert.Single(result.Characters);
        Assert.Equal("Domina", domina.DisplayName);
        string speakerCodes = SpeakerCodeSection(Assert.Single(wire.AssignPrompts));
        Assert.Contains(" = Domina [female]", speakerCodes, StringComparison.Ordinal);
        Assert.DoesNotContain("Domina_1", speakerCodes, StringComparison.Ordinal);
        Assert.DoesNotContain("Domina_2", speakerCodes, StringComparison.Ordinal);
        Assert.Single(speakerCodes.Split('\n'));
    }

    [Fact]
    public async Task Viewpoint_flagged_character_receives_its_first_person_span()
    {
        const string aliceLine = "\"Hello,\" Alice said.";
        const string viewpointLine = "\"I know,\" I replied.";
        string text = aliceLine + " " + viewpointLine;
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Protagonist","variations":["Protagonist"],"gender":"male","viewpoint":true}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence == viewpointLine ? "Protagonist" : "Alice"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory));

        Assert.Equal(["Alice", "Protagonist"], result.Characters.Select(character => character.DisplayName).ToArray());
        Assert.Equal([aliceLine], SpanTexts(text, result.Characters[0].Spans));
        Assert.Equal([viewpointLine], SpanTexts(text, result.Characters[1].Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Viewpoint_flagged_entry_below_the_frequency_threshold_survives_to_chapter_attribution()
    {
        const string viewpointLine = "\"Keep moving,\" I said.";
        string chapterText = string.Join(
            "\n",
            new[] { viewpointLine }.Concat(Enumerable.Range(0, 400).Select(index =>
                $"\"Line {index},\" said Alice. Sentence {index} here with enough words to fill blocks and push the splitter past its budget.")));
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Protagonist","variations":["Protagonist"],"gender":"male","viewpoint":true}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence == viewpointLine ? "Protagonist" : "Alice"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", chapterText)],
            Options(wire.AppDirectory));

        CharacterReview protagonist = result.Characters.Single(character => character.DisplayName == "Protagonist");
        Assert.Equal([viewpointLine], SpanTexts(chapterText, protagonist.Spans));
        Assert.NotEmpty(result.Characters.Single(character => character.DisplayName == "Alice").Spans);
    }

    [Fact]
    public async Task Extract_stage_drops_pronoun_variations_before_the_review_roster()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice","she","Al"],"gender":"female"}]}""",
            """{"merges":[]}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.Equal(["Al"], alice.Aliases);
    }

    private static string[] SpanTexts(string text, IEnumerable<SourceSpan> spans) =>
        spans.Select(span => text.Substring(span.CharStart, span.CharEnd - span.CharStart)).ToArray();

    private static LogEvent Event(LogCapture logs, LogEventLevel level, string onlineEvent) =>
        Assert.Single(
            logs.AtLevel(level),
            logEvent => Text(logEvent, "OnlineEvent") == onlineEvent);

    private static string? Text(LogEvent logEvent, string property) =>
        logEvent.Properties.TryGetValue(property, out LogEventPropertyValue? value)
            && value is ScalarValue { Value: not null } scalar
            ? Convert.ToString(scalar.Value, CultureInfo.InvariantCulture)
            : null;

    private static int? Number(LogEvent logEvent, string property) =>
        int.TryParse(Text(logEvent, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : null;

    private static OnlineAnalysisOptions Options(string appDirectory, int maxConcurrency = 2) =>
        new(appDirectory, maxConcurrency, false);

    private static FakeWire ScriptedWire() => new(
        """{"characters":[{"canonicalName":"Alice","variations":["Alice","Al"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
        """{"merges":[]}""");

    private sealed class FakeWire
    {
        private readonly string _extract;
        private readonly string _merge;
        private readonly string? _assign;
        private readonly Func<string, string>? _assignFactory;
        private readonly List<string> _assignPrompts = [];
        private readonly int _sendDelayMilliseconds;
        private int _mergeFailuresRemaining;
        private int _active;
        private int _maxInFlight;
        private int _extractActive;
        private int _extractMaxInFlight;
        private int _assignActive;
        private int _assignMaxInFlight;

        internal FakeWire(
            string extract,
            string merge,
            string? assign = null,
            int sendDelayMilliseconds = 0,
            int mergeFailures = 0,
            Func<string, string>? assignFactory = null)
        {
            _extract = extract;
            _merge = merge;
            _assign = assign;
            _assignFactory = assignFactory;
            _sendDelayMilliseconds = sendDelayMilliseconds;
            _mergeFailuresRemaining = mergeFailures;
            AppDirectory = WorkPaths.NewCaseDirectory("online-runner");
        }

        internal string AppDirectory { get; }

        internal int MaxInFlight => Volatile.Read(ref _maxInFlight);

        internal int ExtractMaxInFlight => Volatile.Read(ref _extractMaxInFlight);

        internal int AssignMaxInFlight => Volatile.Read(ref _assignMaxInFlight);

        internal IReadOnlyList<string> AssignPrompts
        {
            get
            {
                lock (_assignPrompts)
                {
                    return _assignPrompts.ToArray();
                }
            }
        }

        internal OnlineWireClient ClientFactory(int cap, string directory)
        {
            var http = new HttpClient(new ChatHandler(SendAsync));
            return new OnlineWireClient(
                http,
                [new OnlineEntry("primary", "https://llm.example.com/v1", "key", "model-x", 16000, 8000, null, null)],
                cap,
                directory);
        }

        internal static string FirstAssignmentOnly(string user)
        {
            string[] keys = NumberedKeys(user);
            string[] codes = SpeakerCodes(user);
            return keys.Length == 0 || codes.Length == 0
                ? """{"assignments":{}}"""
                : AssignmentsJson([(keys[0], codes[0])]);
        }

        private static string DefaultAssignments(string user)
        {
            string[] keys = NumberedKeys(user);
            string[] codes = SpeakerCodes(user);
            if (keys.Length == 0 || codes.Length == 0)
            {
                return """{"assignments":{}}""";
            }

            return AssignmentsJson(keys
                .Select((key, index) => (Key: key, Code: codes[index % codes.Length]))
                .ToArray());
        }

        private string AssignmentResponse(string user) =>
            _assign ?? _assignFactory?.Invoke(user) ?? DefaultAssignments(user);

        private string Route(IReadOnlyList<string> roles)
        {
            string user = roles[^1];
            if (user.Contains("<character_list>", StringComparison.Ordinal))
            {
                return _merge;
            }
            if (user.Contains("<speaker_codes>", StringComparison.Ordinal))
            {
                return AssignmentResponse(user);
            }
            return _extract;
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body);
            IReadOnlyList<string> roles = document.RootElement
                .GetProperty("messages")
                .EnumerateArray()
                .Select(message => message.GetProperty("content").GetString() ?? "")
                .ToArray();
            string user = roles[^1];
            if (user.Contains("<speaker_codes>", StringComparison.Ordinal))
            {
                lock (_assignPrompts)
                {
                    _assignPrompts.Add(user);
                }
            }
            bool isExtract = !user.Contains("<character_list>", StringComparison.Ordinal)
                && !user.Contains("<speaker_codes>", StringComparison.Ordinal);
            bool isAssign = user.Contains("<speaker_codes>", StringComparison.Ordinal);
            int current = Interlocked.Increment(ref _active);
            TrackMax(ref _maxInFlight, current);
            int stageCurrent = 0;
            if (isExtract)
            {
                stageCurrent = Interlocked.Increment(ref _extractActive);
                TrackMax(ref _extractMaxInFlight, stageCurrent);
            }
            if (isAssign)
            {
                stageCurrent = Interlocked.Increment(ref _assignActive);
                TrackMax(ref _assignMaxInFlight, stageCurrent);
            }
            try
            {
                if (_sendDelayMilliseconds > 0)
                {
                    await Task.Delay(_sendDelayMilliseconds, CancellationToken.None).ConfigureAwait(false);
                }
                if (user.Contains("<character_list>", StringComparison.Ordinal)
                    && Interlocked.Decrement(ref _mergeFailuresRemaining) >= 0)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                    };
                }
                string content = Route(roles);
                string payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
            }
            finally
            {
                Interlocked.Decrement(ref _active);
                if (isExtract)
                    Interlocked.Decrement(ref _extractActive);
                if (isAssign)
                    Interlocked.Decrement(ref _assignActive);
            }
        }

        private static readonly Regex NumberedLine =
            new(@"^\[([0-9a-z]+)\] (.*)$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private static readonly Regex SpeakerLine =
            new(@"^- ([0-9A-Z]+) = (.+?)(?= \[[^\]]+\]| \(aliases:| \(point of view:|$)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        internal static string[] NumberedKeys(string user) =>
            NumberedLines(user).Select(line => line.Key).ToArray();

        internal static (string Key, string Text)[] NumberedLines(string user)
        {
            int start = user.IndexOf("<numbered_paragraphs>\n", StringComparison.Ordinal)
                + "<numbered_paragraphs>\n".Length;
            int end = user.IndexOf("\n</numbered_paragraphs>", start, StringComparison.Ordinal);
            return NumberedLine.Matches(user[start..end])
                .Select(match => (match.Groups[1].Value, match.Groups[2].Value))
                .ToArray();
        }

        internal static string[] SpeakerCodes(string user)
        {
            int start = user.IndexOf("<speaker_codes>\n", StringComparison.Ordinal)
                + "<speaker_codes>\n".Length;
            int end = user.IndexOf("\n</speaker_codes>", start, StringComparison.Ordinal);
            return SpeakerLine.Matches(user[start..end])
                .Select(match => match.Groups[1].Value)
                .ToArray();
        }

        internal static string AssignByName(string user, Func<string, string?> speakerForSentence)
        {
            var codeByName = SpeakerLine.Matches(SpeakerCodeSection(user))
                .ToDictionary(match => match.Groups[2].Value, match => match.Groups[1].Value, StringComparer.Ordinal);
            var entries = new List<(string Key, string Code)>();
            foreach ((string key, string text) in NumberedLines(user))
            {
                string? speaker = speakerForSentence(text);
                if (speaker is not null)
                {
                    entries.Add((key, codeByName[speaker]));
                }
            }

            return AssignmentsJson(entries.ToArray());
        }

        internal static string AssignmentsJson(params (string Key, string Code)[] entries) =>
            "{\"reasoning\":\"x\",\"assignments\":{"
            + string.Join(",", entries.Select(entry => "\"" + entry.Key + "\":\"" + entry.Code + "\""))
            + "}}";

        private static void TrackMax(ref int field, int current)
        {
            int observed = Volatile.Read(ref field);
            while (current > observed
                && Interlocked.CompareExchange(ref field, current, observed) != observed)
            {
                observed = Volatile.Read(ref field);
            }
        }
    }

    private sealed class ChatHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed record ScriptedReply(HttpStatusCode Status, string Body);

    private sealed class ScriptedHandler(params ScriptedReply[] replies) : HttpMessageHandler
    {
        private readonly Queue<ScriptedReply> _replies = new(replies);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            ScriptedReply reply = _replies.Dequeue();
            return Task.FromResult(new HttpResponseMessage(reply.Status)
            {
                Content = new StringContent(reply.Body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
