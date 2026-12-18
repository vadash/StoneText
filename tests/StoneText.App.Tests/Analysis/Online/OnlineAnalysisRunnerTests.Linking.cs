using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// Grounded Stage 2 linking between exact-name folding and the final Review projection.
/// </summary>
public sealed partial class OnlineAnalysisRunnerTests
{
    [Fact]
    public async Task Shared_cleaned_alias_links_kora_to_sykora_on_high_confidence()
    {
        const string koraLine = "\"Watch your step, Grant,\" Kora said.";
        const string sykoraLine = "\"Stay behind me,\" Sykora ordered.";
        const string sykoraMore = "\"We move at dawn,\" Sykora added.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == koraLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Kora", "female", ["Sykora"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Sykora", "female", ["Princess Sykora", "Kora"])],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, sykoraLine)] = "S1",
                    [KeyFor(lines, sykoraMore)] = "S1",
                }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, koraLine),
                    new Chapter(5, sykoraLine + " " + sykoraMore),
                ],
                Options(wire.AppDirectory));

        CharacterReview sykora = Assert.Single(result.Characters);
        Assert.Equal("Sykora", sykora.DisplayName);
        Assert.Equal(["Princess Sykora", "Kora"], sykora.Aliases);
        Assert.Equal(3, sykora.PassageCount);
        Assert.Equal(
            [koraLine, sykoraLine, sykoraMore],
            SpanTexts(
                new Dictionary<int, string> { [0] = koraLine, [5] = sykoraLine + " " + sykoraMore },
                sykora.Spans));
        ScriptedPair pair = Assert.Single(StageOneWire.ParsePairs(wire.StageTwoPrompts[0]));
        Assert.Equal("alias", pair.Trigger);
    }

    [Theory]
    [InlineData("match", "low")]
    [InlineData("no_match", "high")]
    public async Task Distant_exact_name_below_high_confidence_stays_separate(
        string decision,
        string confidence)
    {
        (AnalysisResult Result, StageOneWire Wire) outcome =
            await AnalyzeMaraAsync("female", "female", pairs => Results(pairs, decision, confidence));

        Assert.Equal(2, outcome.Result.Characters.Count);
        Assert.Single(outcome.Wire.StageTwoPrompts);
    }

    [Fact]
    public async Task Distant_exact_name_links_only_on_a_high_confidence_match()
    {
        (AnalysisResult Result, StageOneWire Wire) linked =
            await AnalyzeMaraAsync("female", "female", MatchHigh);

        CharacterReview mara = Assert.Single(linked.Result.Characters);
        Assert.Equal("Mara", mara.DisplayName);
        Assert.Equal(2, mara.PassageCount);
        Assert.Equal("female", mara.GenderTagByOriginalId[mara.CharacterId]);
        Assert.Single(linked.Wire.StageTwoPrompts);
    }

    [Fact]
    public async Task Male_and_female_distant_names_never_merge_on_a_high_match()
    {
        (AnalysisResult Result, StageOneWire Wire) outcome =
            await AnalyzeMaraAsync("female", "male", MatchHigh);

        Assert.Equal(2, outcome.Result.Characters.Count);
        Assert.Single(outcome.Result.Characters, character => character.DisplayName == "Mara (ch. 1)");
        Assert.Single(outcome.Result.Characters, character => character.DisplayName == "Mara (ch. 6)");
        Assert.Empty(outcome.Wire.StageTwoPrompts);
    }

    private static async Task<(AnalysisResult Result, StageOneWire Wire)> AnalyzeMaraAsync(
        string firstGender,
        string secondGender,
        Func<IReadOnlyList<ScriptedPair>, string> respond)
    {
        const string firstLine = "\"One,\" said Mara.";
        const string secondLine = "\"Two,\" said Mara.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == firstLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Mara", firstGender)],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Mara", secondGender)],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.RespondStageTwo = respond;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, firstLine), new Chapter(5, secondLine)],
                Options(wire.AppDirectory));
        return (result, wire);
    }
    [Fact]
    public async Task Same_block_speakers_with_a_shared_alias_send_no_pair()
    {
        const string aliceLine = "\"One,\" said Alice.";
        const string bethLine = "\"Two,\" said Beth.";
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker("S1", "Alice", "female", ["Aunt May"]),
                new ScriptedSpeaker("S2", "Beth", "female", ["Aunt May"]),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, aliceLine)] = "S1",
                [KeyFor(lines, bethLine)] = "S2",
            }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, aliceLine + " " + bethLine)],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        Assert.Empty(wire.StageTwoPrompts);
    }

    [Fact]
    public async Task Possessive_alias_session_keeps_grant_ajax_fion_and_majordomos_separate()
    {
        const string sykoraLine = "\"Hold the line,\" Sykora said.";
        const string grantLine = "\"Steady,\" Grant said.";
        const string ajaxLine = "\"Ready,\" Ajax said.";
        const string fionLine = "\"Set,\" Fion said.";
        const string majordomoFirst = "\"Dinner is served,\" the majordomo said.";
        const string majordomoSecond = "\"Seconds,\" the majordomo added.";
        const string laterFirst = "\"Dessert,\" the majordomo said.";
        const string laterSecond = "\"Coffee,\" the majordomo added.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == sykoraLine)
            ? Reply(
                [
                    new ScriptedSpeaker(
                        "S1",
                        "Sykora",
                        "female",
                        ["Grant's wife", "Ajax", "Sergeant Ajax", "Fion"]),
                    new ScriptedSpeaker("S2", "Grant", "male"),
                    new ScriptedSpeaker("S3", "Ajax", "male"),
                    new ScriptedSpeaker("S4", "Fion", "female"),
                    new ScriptedSpeaker("S5", "the majordomo", "female"),
                ],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, sykoraLine)] = "S1",
                    [KeyFor(lines, grantLine)] = "S2",
                    [KeyFor(lines, ajaxLine)] = "S3",
                    [KeyFor(lines, fionLine)] = "S4",
                    [KeyFor(lines, majordomoFirst)] = "S5",
                    [KeyFor(lines, majordomoSecond)] = "S5",
                })
            : Reply(
                [new ScriptedSpeaker("S1", "the majordomo", "female")],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, laterFirst)] = "S1",
                    [KeyFor(lines, laterSecond)] = "S1",
                }));
        wire.RespondStageTwo = MatchAll;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(
                        0,
                        sykoraLine + " " + grantLine + " " + ajaxLine + " " + fionLine
                            + " " + majordomoFirst + " " + majordomoSecond),
                    new Chapter(2, laterFirst + " " + laterSecond),
                ],
                Options(wire.AppDirectory));

        Assert.Single(result.Characters, character => character.DisplayName == "Sykora");
        Assert.Single(result.Characters, character => character.DisplayName == "Grant");
        Assert.Single(result.Characters, character => character.DisplayName == "Ajax");
        Assert.Single(result.Characters, character => character.DisplayName == "Fion");
        Assert.Equal(
            2,
            result.Characters.Count(character => character.DisplayName.StartsWith(
                "the majordomo",
                StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Protagonist_links_to_named_viewpoint_only_on_a_high_confidence_match()
    {
        (AnalysisResult Result, StageOneWire Wire) linked =
            await AnalyzeProtagonistAsync(viewpoint: true, MatchHigh);

        CharacterReview elara = Assert.Single(linked.Result.Characters);
        Assert.Equal("Elara", elara.DisplayName);
        ScriptedPair pair = Assert.Single(StageOneWire.ParsePairs(linked.Wire.StageTwoPrompts[0]));
        Assert.Equal("protagonist", pair.Trigger);
    }

    [Fact]
    public async Task Proper_name_beats_a_protagonist_with_more_passages()
    {
        const string elaraLine = "\"Follow me,\" Elara said.";
        string protagonistText = string.Join(
            " ",
            Enumerable.Range(0, 5).Select(index => "\"I spoke " + index + ",\" I said."));
        var wire = new StageOneWire(lines => lines.Any(
                line => line.Text.Contains("I spoke", StringComparison.Ordinal))
            ? Reply(
                [new ScriptedSpeaker("S1", "Protagonist", "unknown", null, true)],
                lines
                    .Where(line => line.Key is not null)
                    .ToDictionary(line => line.Key!, _ => "S1"))
            : Reply(
                [new ScriptedSpeaker("S1", "Elara", "female", null, true)],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, protagonistText), new Chapter(5, elaraLine)],
                Options(wire.AppDirectory));

        CharacterReview elara = Assert.Single(result.Characters);
        Assert.Equal("Elara", elara.DisplayName);
        Assert.Equal(6, elara.PassageCount);
    }

    [Fact]
    public async Task Proper_name_beats_a_bare_role_with_more_passages()
    {
        const string bareFirst = "\"Dinner is served,\" the majordomo said.";
        const string bareSecond = "\"Seconds,\" the majordomo added.";
        const string ottoLine = "\"Fetch it,\" Otto said.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == bareFirst)
            ? Reply(
                [new ScriptedSpeaker("S1", "the majordomo", "male")],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, bareFirst)] = "S1",
                    [KeyFor(lines, bareSecond)] = "S1",
                })
            : Reply(
                [new ScriptedSpeaker("S1", "Otto", "male", ["Majordomo"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, bareFirst + " " + bareSecond),
                    new Chapter(1, ottoLine),
                ],
                Options(wire.AppDirectory));

        CharacterReview otto = Assert.Single(result.Characters);
        Assert.Equal("Otto", otto.DisplayName);
        Assert.Equal(3, otto.PassageCount);
    }

    [Theory]
    [InlineData("match", "low")]
    [InlineData("no_match", "high")]
    public async Task Protagonist_below_high_confidence_stays_separate(
        string decision,
        string confidence)
    {
        (AnalysisResult Result, StageOneWire Wire) outcome = await AnalyzeProtagonistAsync(
            viewpoint: true,
            pairs => Results(pairs, decision, confidence));

        Assert.Equal(2, outcome.Result.Characters.Count);
        Assert.Single(outcome.Wire.StageTwoPrompts);
    }

    [Fact]
    public async Task Protagonist_sends_no_pair_without_a_named_viewpoint_target()
    {
        (AnalysisResult Result, StageOneWire Wire) outcome =
            await AnalyzeProtagonistAsync(viewpoint: false, MatchHigh);

        Assert.Equal(2, outcome.Result.Characters.Count);
        Assert.Empty(outcome.Wire.StageTwoPrompts);
    }

    private static async Task<(AnalysisResult Result, StageOneWire Wire)> AnalyzeProtagonistAsync(
        bool viewpoint,
        Func<IReadOnlyList<ScriptedPair>, string> respond)
    {
        const string protagonistLine = "\"I saw it,\" I said.";
        const string elaraLine = "\"Follow me,\" Elara said.";
        const string elaraMore = "\"Stay close,\" Elara added.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == protagonistLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Protagonist", "unknown", null, true)],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Elara", "female", null, viewpoint)],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, elaraLine)] = "S1",
                    [KeyFor(lines, elaraMore)] = "S1",
                }));
        wire.RespondStageTwo = respond;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, protagonistLine),
                    new Chapter(5, elaraLine + " " + elaraMore),
                ],
                Options(wire.AppDirectory));
        return (result, wire);
    }

    [Fact]
    public async Task Bare_majordomo_near_a_named_majordomo_alias_sends_a_role_proximity_pair()
    {
        const string bareFirst = "\"Dinner is served,\" the majordomo said.";
        const string bareSecond = "\"Seconds,\" the majordomo added.";
        const string ottoLine = "\"Fetch it,\" Otto said.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == bareFirst)
            ? Reply(
                [new ScriptedSpeaker("S1", "the majordomo", "male")],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, bareFirst)] = "S1",
                    [KeyFor(lines, bareSecond)] = "S1",
                })
            : Reply(
                [new ScriptedSpeaker("S1", "Otto", "male", ["Majordomo"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.RespondStageTwo = NoMatchAll;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, bareFirst + " " + bareSecond),
                    new Chapter(1, ottoLine),
                ],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        ScriptedPair pair = Assert.Single(StageOneWire.ParsePairs(wire.StageTwoPrompts[0]));
        Assert.Equal("role_proximity", pair.Trigger);
        Assert.Equal("the majordomo", pair.Left.Name);
        Assert.Equal("Otto", pair.Right.Name);
    }

    [Fact]
    public async Task Bare_guard_near_guard_at_comms_sends_no_pair()
    {
        const string bareFirst = "\"Halt,\" the guard said.";
        const string bareSecond = "\"Stop,\" the guard added.";
        const string ottoLine = "\"Hold it,\" Otto said.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == bareFirst)
            ? Reply(
                [new ScriptedSpeaker("S1", "the guard", "female")],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, bareFirst)] = "S1",
                    [KeyFor(lines, bareSecond)] = "S1",
                })
            : Reply(
                [new ScriptedSpeaker("S1", "Otto", "male", ["Guard at Comms"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, bareFirst + " " + bareSecond),
                    new Chapter(1, ottoLine),
                ],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        Assert.Empty(wire.StageTwoPrompts);
    }

    [Fact]
    public async Task Dedupe_keeps_the_highest_ranked_trigger_once()
    {
        const string maraLine = "\"One,\" said Mara.";
        const string variantFirst = "\"Two,\" Mara said.";
        const string variantSecond = "\"Three,\" Mara added.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == maraLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Mara", "female")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Mara_2", "female", ["Mara"])],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, variantFirst)] = "S1",
                    [KeyFor(lines, variantSecond)] = "S1",
                }));
        wire.RespondStageTwo = NoMatchAll;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, maraLine),
                    new Chapter(5, variantFirst + " " + variantSecond),
                ],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        ScriptedPair pair = Assert.Single(StageOneWire.ParsePairs(wire.StageTwoPrompts[0]));
        Assert.Equal("exact", pair.Trigger);
    }

    [Fact]
    public void Candidate_cap_keeps_four_hundred_pairs()
    {
        List<SpeakerCluster> clusters = [];
        for (int index = 0; index < 30; index++)
        {
            var cluster = new SpeakerCluster(index, "name" + index, false, true);
            cluster.Add(
                new StageOneOccurrence(
                    index,
                    index,
                    "S1",
                    "Name" + index,
                    ["Aunt May"],
                    ["Aunt May"],
                    "female",
                    false,
                    [0],
                    ["sample"],
                    [new SourceSpan(index, 0, 1)]),
                index);
            clusters.Add(cluster);
        }

        Assert.Equal(400, GroundedLinker.BuildCandidates(clusters).Count);
    }

    [Fact]
    public async Task Twenty_one_pairs_split_into_two_batches_with_bounded_samples_and_progress()
    {
        var wire = new StageOneWire(lines =>
        {
            string text = lines.Single(line => line.Key is not null).Text;
            const string suffix = " said.";
            string name = text.EndsWith(suffix, StringComparison.Ordinal)
                ? text[..^suffix.Length]
                : text;
            int cut = name.LastIndexOf("\" ", StringComparison.Ordinal);
            name = cut >= 0 ? name[(cut + 2)..] : name.Trim('"', ' ', ',');
            return Reply(
                [new ScriptedSpeaker("S1", name, "female", ["Aunt May"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" });
        });
        wire.RespondStageTwo = NoMatchAll;
        var progress = new RecordingProgress();

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, "\"" + new string('a', 240) + ",\" Mara said."),
                    new Chapter(1, "\"One,\" Mara said."),
                    new Chapter(2, "The wind moved."),
                    new Chapter(3, "\"Two,\" Mara said."),
                    new Chapter(4, "The rain kept falling."),
                    new Chapter(5, "\"Three,\" Nora said."),
                    new Chapter(6, "\"Four,\" Olga said."),
                    new Chapter(7, "\"Five,\" Pia said."),
                    new Chapter(8, "\"Six,\" Quinn said."),
                    new Chapter(9, "\"Seven,\" Rhea said."),
                    new Chapter(10, "\"Eight,\" Sara said."),
                ],
                Options(wire.AppDirectory),
                progress);

        Assert.Equal(
            ["Mara", "Nora", "Olga", "Pia", "Quinn", "Rhea", "Sara"],
            result.Characters.Select(character => character.DisplayName));
        Assert.Equal(2, wire.StageTwoPrompts.Count);
        ScriptedPair[][] batches =
        [
            .. wire.StageTwoPrompts.Select(prompt => StageOneWire.ParsePairs(prompt)),
        ];
        Assert.Contains(batches, batch => batch.Length == 20);
        Assert.Contains(batches, batch => batch.Length == 1);
        ScriptedPair[] allPairs = [.. batches.SelectMany(batch => batch)];
        foreach (ScriptedPair pair in allPairs)
        {
            Assert.True(pair.Left.Samples.Count <= 2);
            Assert.True(pair.Right.Samples.Count <= 2);
            Assert.All(pair.Left.Samples, sample => Assert.True(sample.Length <= 200));
            Assert.All(pair.Right.Samples, sample => Assert.True(sample.Length <= 200));
            Assert.True(pair.Left.Aliases.Count <= 12);
            Assert.True(pair.Right.Aliases.Count <= 12);
        }

        ScriptedSide[] maraSides = allPairs
            .SelectMany(pair => new[] { pair.Left, pair.Right })
            .Where(side => side.Name == "Mara")
            .ToArray();
        Assert.NotEmpty(maraSides);
        Assert.All(maraSides, side => Assert.Equal("1-2, 4", side.Chapters));
        Assert.Equal(2, wire.StageTwoTemperatures.Count);
        Assert.All(wire.StageTwoTemperatures, temperature => Assert.Equal(0.0, temperature ?? -1));
        WorkerProtocol.AnalysisProgress[] reports = progress.Snapshot();
        string[] stageTwoStages =
        [
            .. reports
                .Where(report => report.Stage.StartsWith("stage 2 ", StringComparison.Ordinal))
                .Select(report => report.Stage),
        ];
        Assert.Equal(["stage 2 1/2 batches", "stage 2 2/2 batches"], stageTwoStages);
    }

    [Fact]
    public async Task Stage_two_batches_run_concurrently_when_the_wire_cap_allows()
    {
        List<SpeakerCluster> clusters = [];
        for (int index = 0; index < 7; index++)
        {
            var cluster = new SpeakerCluster(index, "name" + index, isSystem: false, isFoldable: true);
            cluster.Add(
                new StageOneOccurrence(
                    index,
                    index,
                    "S1",
                    "Name" + index,
                    ["Aunt May"],
                    ["Aunt May"],
                    "female",
                    false,
                    [0],
                    ["sample"],
                    [new SourceSpan(index, 0, 1)]),
                index);
            clusters.Add(cluster);
        }

        var bothArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0;
        int peak = 0;
        int timedOut = 0;
        var http = new HttpClient(new ChatHandler(async (_, cancellationToken) =>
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
                bothArrived.TrySetResult();
            }

            if (Volatile.Read(ref timedOut) == 0)
            {
                try
                {
                    await bothArrived.Task
                        .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    Volatile.Write(ref timedOut, 1);
                }
            }

            Interlocked.Decrement(ref inFlight);
            string payload = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new { message = new { content = "{\"results\":[]}" } },
                },
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        }));
        using var client = new OnlineWireClient(
            http,
            [
                new OnlineEntry(
                    "primary",
                    "https://llm.example.com/v1",
                    "key",
                    "model-x",
                    16000,
                    8000,
                    null,
                    null),
            ],
            2,
            WorkPaths.NewCaseDirectory("stage-two-concurrency"),
            TimeSpan.FromMinutes(4),
            null,
            null);

        IReadOnlyList<SpeakerCluster> linked = await GroundedLinker.LinkAsync(
            clusters,
            client,
            streaming: false,
            batchCompleted: null,
            CancellationToken.None);

        Assert.Equal(7, linked.Count);
        Assert.Equal(2, Volatile.Read(ref peak));
    }

    [Fact]
    public async Task Malformed_batch_is_retried_once_then_links_on_a_valid_reply()
    {
        int calls = 0;
        (AnalysisResult Result, StageOneWire Wire) outcome =
            await AnalyzeMaraAsync(
                "female",
                "female",
                pairs =>
                {
                    calls++;
                    return calls == 1 ? "not json" : MatchHigh(pairs);
                });

        Assert.Equal(2, calls);
        Assert.Single(outcome.Result.Characters);
    }

    [Fact]
    public async Task Batch_failing_twice_resolves_every_pair_as_no_match()
    {
        int calls = 0;
        (AnalysisResult Result, StageOneWire Wire) outcome =
            await AnalyzeMaraAsync(
                "female",
                "female",
                _ =>
                {
                    calls++;
                    return "not json";
                });

        Assert.Equal(2, calls);
        Assert.Equal(2, outcome.Result.Characters.Count);
    }

    [Fact]
    public async Task Rejected_pair_cannot_chain_through_another_accepted_pair()
    {
        const string aliceLine = "\"One,\" said Alice.";
        const string caraLine = "\"Two,\" said Cara.";
        const string bethLine = "\"Three,\" said Beth.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == aliceLine)
            ? Reply(
                [
                    new ScriptedSpeaker("S1", "Alice", "female", ["Aunt May"]),
                    new ScriptedSpeaker("S2", "Cara", "female", ["Aunt May"]),
                ],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, aliceLine)] = "S1",
                    [KeyFor(lines, caraLine)] = "S2",
                })
            : Reply(
                [new ScriptedSpeaker("S1", "Beth", "female", ["Aunt May"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, aliceLine + " " + caraLine),
                    new Chapter(5, bethLine),
                ],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview merged = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview separate = result.Characters.Single(character => character.DisplayName == "Cara");
        Assert.Equal(2, merged.PassageCount);
        Assert.Equal(
            [aliceLine, bethLine],
            SpanTexts(
                new Dictionary<int, string>
                {
                    [0] = aliceLine + " " + caraLine,
                    [5] = bethLine,
                },
                merged.Spans));
        Assert.Equal([caraLine], SpanTexts(aliceLine + " " + caraLine, separate.Spans));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejected_or_omitted_pair_blocks_a_complete_linkage_chain(bool omitRejected)
    {
        const string aliceLine = "\"One,\" said Alice.";
        const string bethLine = "\"Two,\" said Beth.";
        const string caraLine = "\"Three,\" said Cara.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == aliceLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Alice", "female", ["Aunt May"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : lines.Any(line => line.Text == bethLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Beth", "female", ["Aunt May"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Cara", "female", ["Aunt May"])],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        bool Rejects(ScriptedPair pair) =>
            (pair.Left.Name == "Alice" && pair.Right.Name == "Cara")
            || (pair.Left.Name == "Cara" && pair.Right.Name == "Alice");
        wire.RespondStageTwo = pairs =>
            JsonSerializer.Serialize(new
            {
                results = pairs
                    .Where(pair => !omitRejected || !Rejects(pair))
                    .Select(pair => new
                    {
                        pair_id = pair.PairId,
                        decision = Rejects(pair) ? "no_match" : "match",
                        confidence = Rejects(pair) ? "low" : "high",
                        evidence = (string?)null,
                    }),
            });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, aliceLine),
                    new Chapter(5, bethLine),
                    new Chapter(10, caraLine),
                ],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview merged = Assert.Single(result.Characters, character => character.DisplayName == "Alice");
        Assert.Equal(2, merged.PassageCount);
        CharacterReview separate = Assert.Single(result.Characters, character => character.DisplayName == "Cara");
        Assert.Equal(1, separate.PassageCount);
    }

    [Fact]
    public async Task System_cluster_never_reaches_the_linking_wire()
    {
        const string alertFirst = "\"Alert,\" System said.";
        const string maraLine = "\"One,\" said Mara.";
        const string alertSecond = "\"Clear,\" System said.";
        const string koraLine = "\"Two,\" Kora said.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == maraLine)
            ? Reply(
                [
                    new ScriptedSpeaker("S1", "System", "female"),
                    new ScriptedSpeaker("S2", "Mara", "female", ["Kora"]),
                ],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, alertFirst)] = "S1",
                    [KeyFor(lines, maraLine)] = "S2",
                })
            : Reply(
                [
                    new ScriptedSpeaker("S1", "System", "female"),
                    new ScriptedSpeaker("S2", "Kora", "female"),
                ],
                new Dictionary<string, string>
                {
                    [KeyFor(lines, alertSecond)] = "S1",
                    [KeyFor(lines, koraLine)] = "S2",
                }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [
                    new Chapter(0, alertFirst + " " + maraLine),
                    new Chapter(5, alertSecond + " " + koraLine),
                ],
                Options(wire.AppDirectory));

        Assert.Single(result.Characters, character => character.DisplayName == "System");
        Assert.Single(result.Characters, character => character.DisplayName == "Mara");
        Assert.All(
            wire.StageTwoPrompts.SelectMany(StageOneWire.ParsePairs),
            pair =>
            {
                Assert.NotEqual("System", pair.Left.Name);
                Assert.NotEqual("System", pair.Right.Name);
            });
    }

    [Fact]
    public async Task Short_given_name_links_to_the_full_name_on_a_high_confidence_match()
    {
        const string fanLine = "\"Run,\" Fan said.";
        const string brotherLine = "\"Wait,\" Brother Fan said.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == fanLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Fan", "female")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" })
            : Reply(
                [new ScriptedSpeaker("S1", "Brother Fan", "female")],
                new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));
        wire.RespondStageTwo = MatchHigh;

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, fanLine), new Chapter(1, brotherLine)],
                Options(wire.AppDirectory));

        CharacterReview fan = Assert.Single(result.Characters);
        Assert.Equal("Brother Fan", fan.DisplayName);
        ScriptedPair pair = Assert.Single(StageOneWire.ParsePairs(wire.StageTwoPrompts[0]));
        Assert.Equal("token", pair.Trigger);
    }

}
