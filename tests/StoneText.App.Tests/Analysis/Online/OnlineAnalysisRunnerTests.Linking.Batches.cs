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
/// Stage 2 batch splitting, bounded request sampling, progress reporting, and concurrent batch
/// execution under the wire concurrency cap.
/// </summary>
public sealed partial class OnlineAnalysisRunnerTests
{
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
}
