using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The live online pipeline at the chapter seam: canned extract, merge, and assign stages
/// yield merged rosters, character spans, gender evidence, and unknown-span routing.
/// Failures name the entry and block without exposing credentials.
/// </summary>
public sealed class OnlineAnalysisRunnerTests
{

    [Fact]
    public async Task Chapter_attribution_yields_roster_spans_gender_evidence_and_unknown_routing()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice","Al"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"},{"canonicalName":"Tower","variations":["Tower"],"gender":"unknown"}]}""",
            """{"merges":[]}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        const string narration = "The wind moved through the trees.";
        string text = "\"Hello Bob,\" said Alice. \"Hi Alice,\" replied Bob. \"Stay back,\" said the Tower.\n\n" + narration;

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        Assert.Equal(
            ["Alice", "Bob", "Tower"],
            result.Characters.Select(character => character.CharacterId).OrderBy(name => name, StringComparer.Ordinal));
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        CharacterReview tower = result.Characters.Single(character => character.DisplayName == "Tower");
        Assert.Equal(["Al"], alice.Aliases);
        Assert.Empty(bob.Aliases);
        Assert.Empty(tower.Aliases);
        Assert.Equal(1, alice.PassageCount);
        Assert.Equal(1, bob.PassageCount);
        Assert.Equal(1, tower.PassageCount);
        Assert.Equal(["\"Hello Bob,\" said Alice."], SpanTexts(text, alice.Spans));
        Assert.Equal(["\"Hi Alice,\" replied Bob."], SpanTexts(text, bob.Spans));
        Assert.Equal(["\"Stay back,\" said the Tower."], SpanTexts(text, tower.Spans));
        Assert.Equal(CastingPreference.Female, alice.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, alice.PreferenceSource);
        Assert.Equal(new Dictionary<string, string> { ["Alice"] = "female" }, alice.GenderTagByOriginalId);
        Assert.Equal(CastingPreference.Male, bob.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, bob.PreferenceSource);
        Assert.Equal(EvidenceStatus.Absent, tower.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, tower.Suggestion);
        Assert.Equal(PreferenceSource.None, tower.PreferenceSource);
        Assert.Equal(new Dictionary<string, string> { ["Tower"] = "unknown" }, tower.GenderTagByOriginalId);
        SourceSpan unknown = Assert.Single(result.UnknownSpans);
        Assert.Equal(narration, text.Substring(unknown.CharStart, unknown.CharEnd - unknown.CharStart));
    }

    [Fact]
    public async Task Claims_in_two_extract_blocks_merge_and_keep_later_gender_evidence()
    {
        const string firstExtract =
            """{"characters":[{"canonicalName":"Boris","variations":["Boris","Rex"],"gender":"unknown"},{"canonicalName":"Bartholomew","variations":["Bartholomew","Rex"],"gender":"unknown"}]}""";
        const string secondExtract =
            """{"characters":[{"canonicalName":"Boris","variations":["Boris","Rex"],"gender":"female"},{"canonicalName":"Bartholomew","variations":["Bartholomew","Rex"],"gender":"unknown"}]}""";
        string text = ChapterWithTwoExtractBlocks("Boris", "Bartholomew");
        var wire = new FakeWire(
            firstExtract,
            """{"merges":[[0,1]]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Boris"),
            extractFactory: input => input.Contains("Second line 0", StringComparison.Ordinal)
                ? secondExtract
                : firstExtract);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview boris = Assert.Single(result.Characters);
        Assert.Equal("Boris", boris.DisplayName);
        Assert.Equal(["Rex", "Bartholomew"], boris.Aliases);
        Assert.Equal(403, boris.PassageCount);
        Assert.Equal(403, boris.Spans.Count);
        Assert.Equal(0, boris.Spans[0].CharStart);
        Assert.Equal(text.Length, boris.Spans[^1].CharEnd);
        Assert.Equal(CastingPreference.Female, boris.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, boris.PreferenceSource);
        Assert.Equal(new Dictionary<string, string> { ["Boris"] = "female" }, boris.GenderTagByOriginalId);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Token_links_fold_shared_name_families_and_keep_every_speaker_span()
    {
        const string extract =
            """{"characters":[{"canonicalName":"Sykora","variations":["Sykora","Princess Sykora"],"gender":"female"},{"canonicalName":"Princess Sykora","variations":["Sykora","Kora"],"gender":"female"}]}""";
        string text = ChapterWithTwoExtractBlocks("Sykora", "Princess Sykora");
        var wire = new FakeWire(
            extract,
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Sykora"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview sykora = Assert.Single(result.Characters);
        Assert.Equal("Sykora", sykora.DisplayName);
        Assert.Equal(["Princess Sykora", "Kora"], sykora.Aliases);
        Assert.Equal(403, sykora.PassageCount);
        Assert.Equal(403, sykora.Spans.Count);
        Assert.Equal(0, sykora.Spans[0].CharStart);
        Assert.Equal(text.Length, sykora.Spans[^1].CharEnd);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Shared_alias_outside_both_canonicals_does_not_fold_families()
    {
        const string extract =
            """{"characters":[{"canonicalName":"Alexander Gray","variations":["Alexander Gray","Alex"],"gender":"male"},{"canonicalName":"Mary","variations":["Mary","Alex"],"gender":"female"}]}""";
        string text = ChapterWithTwoExtractBlocks("Alexander Gray", "Mary");
        var wire = new FakeWire(
            extract,
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence.Contains("Second line", StringComparison.Ordinal) ? "Mary" : "Alexander Gray"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        Assert.Equal(["Alexander Gray", "Mary"], result.Characters.Select(character => character.DisplayName).ToArray());
        Assert.All(result.Characters, character => Assert.Equal(["Alex"], character.Aliases));
        Assert.Equal(400, result.Characters[0].PassageCount);
        Assert.Equal(3, result.Characters[1].PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Once_claimed_shared_form_never_merges_characters_at_consensus()
    {
        const string aikerimLine = "\"First,\" said Aikerim.";
        const string dominaLine = "\"Second,\" said Domina.";
        const string protagonistLine = "\"Third,\" said the Protagonist.";
        string text = string.Join(" ", aikerimLine, dominaLine, protagonistLine);
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Aikerim","variations":["Aikerim"],"gender":"female"},{"canonicalName":"Domina","variations":["Domina","Aikerim Adal"],"gender":"female"},{"canonicalName":"Protagonist","variations":["Aikerim","the Protagonist"],"gender":"unknown"}]}""",
            """{"merges":[[1,2]]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence switch
                {
                    var line when line == aikerimLine => "Aikerim",
                    var line when line == dominaLine => "Domina",
                    _ => "Protagonist",
                }));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        Assert.Equal(
            ["Aikerim", "Domina", "Protagonist"],
            result.Characters.Select(character => character.DisplayName).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal([aikerimLine], SpanTexts(text, result.Characters.Single(character => character.DisplayName == "Aikerim").Spans));
        Assert.Equal([dominaLine], SpanTexts(text, result.Characters.Single(character => character.DisplayName == "Domina").Spans));
        Assert.Equal([protagonistLine], SpanTexts(text, result.Characters.Single(character => character.DisplayName == "Protagonist").Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Canonical_precedence_keeps_the_fuller_proper_name_and_its_gender_evidence()
    {
        const string extract =
            """{"characters":[{"canonicalName":"Alexander Gray","variations":["Alexander Gray","Alex","Rex"],"gender":"male"},{"canonicalName":"Alex","variations":["Alex","Rex"],"gender":"male"},{"canonicalName":"Protagonist","variations":["Protagonist","Rex"],"gender":"male"}]}""";
        string text = ChapterWithTwoExtractBlocks("Alexander Gray", "Alex");
        var wire = new FakeWire(
            extract,
            """{"merges":[[0,1,2]]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Alexander Gray"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview alexander = Assert.Single(result.Characters);
        Assert.Equal("Alexander Gray", alexander.DisplayName);
        Assert.Equal(["Alex", "Rex"], alexander.Aliases);
        Assert.Equal(403, alexander.PassageCount);
        Assert.Equal(CastingPreference.Male, alexander.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, alexander.PreferenceSource);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Trimmed_case_insensitive_canonical_claim_links_across_blocks()
    {
        const string extract =
            """{"characters":[{"canonicalName":"Erf","variations":["Erf"],"gender":"male"},{"canonicalName":"Protagonist","variations":["  erf  ","the Protagonist"],"gender":"unknown"}]}""";
        string text = ChapterWithTwoExtractBlocks("Erf", "the Protagonist");
        var wire = new FakeWire(
            extract,
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Erf"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview erf = Assert.Single(result.Characters);
        Assert.Equal("Erf", erf.DisplayName);
        Assert.Contains("the Protagonist", erf.Aliases);
        Assert.Equal(403, erf.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Viewpoint_survives_a_consensus_merge_and_keeps_its_first_person_span()
    {
        const string extract =
            """{"characters":[{"canonicalName":"Aikerim","variations":["Aikerim"],"gender":"female"},{"canonicalName":"Aikerim","variations":["Aikerim"],"gender":"female"},{"canonicalName":"Protagonist","variations":["Aikerim","the Protagonist"],"gender":"unknown","viewpoint":true}]}""";
        const string viewpointLine = "\"I know,\" I replied.";
        string text = ChapterWithTwoExtractBlocks("Aikerim", "Aikerim") + "\n" + viewpointLine;
        var wire = new FakeWire(
            extract,
            """{"merges":[[0,1]]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Aikerim"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview aikerim = Assert.Single(result.Characters);
        Assert.Equal("Aikerim", aikerim.DisplayName);
        Assert.Contains("the Protagonist", aikerim.Aliases);
        Assert.Equal(404, aikerim.PassageCount);
        Assert.Equal([viewpointLine], SpanTexts(text, aikerim.Spans.TakeLast(1)));
        Assert.Equal(CastingPreference.Female, aikerim.Suggestion);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Shared_pronouns_neither_link_characters_nor_survive_as_aliases()
    {
        const string sullaLine = "\"Hello,\" said Sulla.";
        const string erfLine = "\"Hi,\" said Erf.";
        string text = sullaLine + " " + erfLine;
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Sulla","variations":["Sulla","he"," him ","the general"],"gender":"male"},{"canonicalName":"Erf","variations":["Erf","she","her"],"gender":"female"}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence == sullaLine ? "Sulla" : "Erf"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview sulla = result.Characters.Single(character => character.DisplayName == "Sulla");
        CharacterReview erf = result.Characters.Single(character => character.DisplayName == "Erf");
        Assert.Equal(["the general"], sulla.Aliases);
        Assert.Empty(erf.Aliases);
        Assert.Equal([sullaLine], SpanTexts(text, sulla.Spans));
        Assert.Equal([erfLine], SpanTexts(text, erf.Spans));
        Assert.Empty(result.UnknownSpans);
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
            [new Chapter(0, text)],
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
            [new Chapter(0, text)],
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
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview domina = Assert.Single(result.Characters);
        Assert.Equal("Domina", domina.DisplayName);
        Assert.Equal([firstQuote, reply], SpanTexts(text, domina.Spans));
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Continuity_tie_keeps_an_untagged_reply_with_the_tagged_speaker()
    {
        const string taggedQuote = "\"Alice left,\" said Bob.";
        const string untaggedQuote = "\"Bob waited.\"";
        string text = taggedQuote + " " + untaggedQuote;
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(user, _ => "Bob"));
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory));

        CharacterReview bob = Assert.Single(result.Characters);
        Assert.Equal("Bob", bob.DisplayName);
        Assert.Equal([taggedQuote, untaggedQuote], SpanTexts(text, bob.Spans));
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
            [new Chapter(0, text)],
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
            [new Chapter(0, text)],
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
        string text = "\"Hello,\" said Alice.\n\n" + narration;

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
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
            [new Chapter(0, text)],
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
    public async Task Blank_lines_split_a_fused_quote_from_its_narration()
    {
        string quote = "\"Six hours. No more.\"";
        string narration = "Simon was half-convinced that the man was a secret Chronomancer of some kind.";
        string text = quote + "\n\n" + narration;
        Assert.Equal([0, quote.Length + 2], CalibreText.ParagraphStarts(text));

        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, text)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview quoted = Assert.Single(result.Characters);
        SourceSpan quoteSpan = Assert.Single(quoted.Spans);
        Assert.Equal(0, quoteSpan.SpineIndex);
        Assert.Equal(quote, text.Substring(quoteSpan.CharStart, quoteSpan.CharEnd - quoteSpan.CharStart));
        SourceSpan narrationSpan = Assert.Single(result.UnknownSpans);
        Assert.Equal(0, narrationSpan.SpineIndex);
        Assert.Equal(narration, text.Substring(narrationSpan.CharStart, narrationSpan.CharEnd - narrationSpan.CharStart));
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
            [new Chapter(0, chapterText)],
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
    public async Task Wire_exhaustion_names_entry_and_block_without_logging_credentials()
    {
        const string secret = "secret-api-key";
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.InternalServerError, "{}"));
        using var http = new HttpClient(handler);
        using var logs = new LogCapture();
        string appDirectory = WorkPaths.NewCaseDirectory("online-runner-exhaustion");
        var entries = new[] { new OnlineEntry("primary", "https://llm.example.com/v1", secret, "model-x", 16000, 8000, null, null) };
        var runner = new OnlineAnalysisRunner((cap, directory) => new OnlineWireClient(http, entries, cap, directory));

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "\"Hello,\" said Alice.")],
                new OnlineAnalysisOptions(appDirectory, 2, false),
                null,
                CancellationToken.None));

        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains("extract/block-0", failure.Message, StringComparison.Ordinal);
        Assert.Contains(
            logs.Events,
            logEvent => logEvent.RenderMessage().Contains("primary", StringComparison.Ordinal)
                && logEvent.RenderMessage().Contains("extract/block-0", StringComparison.Ordinal));
        Assert.DoesNotContain(
            logs.Events,
            logEvent => logEvent.RenderMessage().Contains(secret, StringComparison.Ordinal)
                || logEvent.Properties.Values.Any(property =>
                    property.ToString().Contains(secret, StringComparison.Ordinal)));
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
                [new Chapter(0, "\"Hello,\" said Alice.")],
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
                [new Chapter(0, "\"Hello,\" said Alice.")],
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
            [new Chapter(0, chapterText)],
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
            [new Chapter(0, "\"Explain.\" Domina folded her arms. \"What do you need first?\"")],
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
    public async Task AnalyzeOnline_commits_span_surgery_over_raw_votes()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-surgery");
        string longNarration = "N" + new string('x', 227) + ".";
        string sandwichNarration = "B" + new string('y', 103);
        string firstQuote = "\"Hello, " + new string('q', 100) + ",\" said Maut-mai.";
        string secondQuote = "\"Stay,\" said Maut-mai.";
        string unknownQuote = "\"Unknown " + new string('u', 104) + ".\"";
        string cutParagraph = longNarration + " " + firstQuote;
        string epub = EpubBuilder.Book()
            .AddChapterParagraphs(
                "Text/ch01.xhtml",
                "One",
                [cutParagraph, sandwichNarration, unknownQuote, secondQuote])
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "surgery.epub");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot);
        workflow.Import(epub);
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Erf","variations":["Erf"],"gender":"male"},{"canonicalName":"Maut-mai","variations":["Maut-mai"],"gender":"female"}]}""",
            """{"merges":[]}""",
            assignFactory: user => FakeWire.AssignByName(
                user,
                sentence => sentence == longNarration
                    ? "Erf"
                    : sentence == sandwichNarration || sentence == unknownQuote
                        ? null
                        : "Maut-mai"));
        File.WriteAllText(
            Path.Combine(wire.AppDirectory, ".env"),
            """{"name":"primary","type":"openai","url":"https://llm.example.com/v1","key":"secret","model":"model-x","max_input_tokens":16000,"max_output_tokens":8000}""" + "\n");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        Chapter chapter = Assert.Single(workflow.ReadSnapshot().Import!.IncludedChapters);
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(chapter.Text);
        CharacterReview erf = VotedCharacter("Erf");
        CharacterReview mautMai = VotedCharacter("Maut-mai");
        VotedSpan[] rawVotes = sentences.Select(sentence => new VotedSpan(
            sentence.Span,
            sentence.Text == longNarration
                ? erf
                : sentence.Text == firstQuote || sentence.Text == secondQuote
                    ? mautMai
                    : null)).ToArray();
        SourceSpan[] quoteSpans = sentences
            .Where(sentence => sentence.Text.IndexOfAny(['"', '“', '”', '«', '»', '„', '‘', '‹', '›']) >= 0)
            .Select(sentence => sentence.Span)
            .ToArray();
        IReadOnlyList<VotedSpan> expectedVotes = SpanSurgery.Apply(rawVotes, quoteSpans);

        AnalysisResult result = workflow.AnalyzeOnline(runner, Options(wire.AppDirectory, 1));

        VotedSpan[] actualVotes = result.Characters
            .SelectMany(character => character.Spans.Select(span => new VotedSpan(span, character)))
            .Concat(result.UnknownSpans.Select(span => new VotedSpan(span, null)))
            .ToArray();
        Assert.Equal(
            expectedVotes
                .OrderBy(vote => vote.Span.SpineIndex)
                .ThenBy(vote => vote.Span.CharStart)
                .ThenBy(vote => vote.Span.CharEnd)
                .ThenBy(vote => vote.Character is null)
                .Select(vote => (vote.Span, vote.Character?.CharacterId)),
            actualVotes
                .OrderBy(vote => vote.Span.SpineIndex)
                .ThenBy(vote => vote.Span.CharStart)
                .ThenBy(vote => vote.Span.CharEnd)
                .ThenBy(vote => vote.Character is null)
                .Select(vote => (vote.Span, vote.Character?.CharacterId)));
    }

    private static CharacterReview VotedCharacter(string name) =>
        new(name, name, 0, [], [], [], [name],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, string>(),
            new Dictionary<string, CastingPreference>());

    private static string[] SpanTexts(string text, IEnumerable<SourceSpan> spans) =>
        spans.Select(span => text.Substring(span.CharStart, span.CharEnd - span.CharStart)).ToArray();

    private static OnlineAnalysisOptions Options(string appDirectory, int maxConcurrency = 2) =>
        new(appDirectory, maxConcurrency, false);

    private static FakeWire ScriptedWire() => new(
        """{"characters":[{"canonicalName":"Alice","variations":["Alice","Al"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
        """{"merges":[]}""");

    private static string ChapterWithTwoExtractBlocks(
        string firstSpeaker,
        string secondSpeaker,
        int secondLineCount = 3)
    {
        string firstBlock = string.Join(
            "\n",
            Enumerable.Range(0, 400).Select(index =>
                $"\"Filler line {index} carries enough words to exhaust the extract budget,\" said {firstSpeaker}."));
        string secondBlock = string.Join(
            "\n",
            Enumerable.Range(0, secondLineCount).Select(index => $"\"Second line {index},\" said {secondSpeaker}."));
        return firstBlock + "\n***\n" + secondBlock;
    }

    private sealed class FakeWire
    {
        private readonly string _extract;
        private readonly Func<string, string>? _extractFactory;
        private readonly string _merge;
        private readonly string? _assign;
        private readonly Func<string, string>? _assignFactory;
        private readonly List<string> _assignPrompts = [];

        internal FakeWire(
            string extract,
            string merge,
            string? assign = null,
            Func<string, string>? assignFactory = null,
            Func<string, string>? extractFactory = null)
        {
            _extract = extract;
            _merge = merge;
            _assign = assign;
            _assignFactory = assignFactory;
            AppDirectory = WorkPaths.NewCaseDirectory("online-runner");
            _extractFactory = extractFactory;
        }

        internal string AppDirectory { get; }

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
            return ExtractResponse(user);
        }

        private string ExtractResponse(string user)
        {
            const string startTag = "<input_text>\n";
            int start = user.IndexOf(startTag, StringComparison.Ordinal) + startTag.Length;
            int end = user.IndexOf("\n</input_text>", start, StringComparison.Ordinal);
            return _extractFactory?.Invoke(user[start..end]) ?? _extract;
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
            string content = Route(roles);
            string payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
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
