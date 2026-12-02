using System.Diagnostics;
using System.Net.Http;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;

namespace GoldenCapture;

internal static class CaptureCommand
{
    public static async Task<int> RunAsync(CommandLine command)
    {
        string outDirectory = Path.GetFullPath(command.Require("out"));
        string envDirectory = Path.GetFullPath(command.Get("env-dir") ?? ".");
        int concurrency = command.GetInt("concurrency", 4);
        if (concurrency < 1)
        {
            throw new InvalidOperationException("Option '--concurrency' must be at least 1.");
        }

        Manifest manifest = JsonIo.Read<Manifest>(Path.Combine(Workspace.FixtureRoot, "manifest.json"));
        string head = Workspace.ReadHead();
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        EntryRecord[] entries = OnlineEntry.Load(envDirectory)
            .Select(entry => new EntryRecord { Name = entry.Name, Model = entry.Model })
            .ToArray();

        Directory.CreateDirectory(outDirectory);
        List<IndexRunRecord> indexRuns = [];
        foreach ((string run, string[] fixturePaths) in manifest.Runs)
        {
            FixtureChapter[] fixtures = fixturePaths
                .Select(path => JsonIo.Read<FixtureChapter>(Workspace.FixturePath(path)))
                .ToArray();
            Chapter[] chapters = fixtures
                .Select((fixture, index) => new Chapter(index, fixture.Text, fixture.Title))
                .ToArray();
            OnlineAnalysisOptions options = new(envDirectory, concurrency);
            OnlineAnalysisRunner runner = new(
                (cap, directory) => new OnlineWireClient(
                    new HttpClient(),
                    OnlineEntry.Load(directory),
                    cap,
                    directory));

            Stopwatch stopwatch = Stopwatch.StartNew();
            AnalysisResult result = await runner.AnalyzeAsync(chapters, options).ConfigureAwait(false);
            stopwatch.Stop();
            long elapsedMs = stopwatch.ElapsedMilliseconds;

            RunDocument document = new()
            {
                Run = run,
                Head = head,
                CapturedAt = capturedAt,
                Entries = entries,
                Concurrency = concurrency,
                Chapters = BuildChapters(fixturePaths, fixtures, chapters),
                Result = new ResultRecord
                {
                    Characters = result.Characters
                        .Select(character => new CharacterRecord
                        {
                            Id = character.CharacterId,
                            DisplayName = character.DisplayName,
                            Spans = character.Spans.Select(ToSpan).ToArray(),
                        })
                        .ToArray(),
                    UnknownSpans = result.UnknownSpans.Select(ToSpan).ToArray(),
                    FailedBlocks = result.FailedBlocks
                        .Select(block => new FailedBlockRecord
                        {
                            SpineIndex = block.SpineIndex,
                            BlockIndex = block.BlockIndex,
                        })
                        .ToArray(),
                },
                ElapsedMs = elapsedMs,
            };

            JsonIo.Write(Path.Combine(outDirectory, run + ".json"), document);
            indexRuns.Add(new IndexRunRecord
            {
                Run = run,
                Characters = document.Result.Characters.Length,
                UnknownSpans = document.Result.UnknownSpans.Length,
                FailedBlocks = document.Result.FailedBlocks.Length,
                ElapsedMs = elapsedMs,
            });
            Console.WriteLine(
                $"{run}: {document.Result.Characters.Length} characters, "
                + $"{document.Result.UnknownSpans.Length} unknown spans, "
                + $"{document.Result.FailedBlocks.Length} failed blocks, {elapsedMs} ms");
        }

        JsonIo.Write(
            Path.Combine(outDirectory, "index.json"),
            new IndexDocument { Head = head, CapturedAt = capturedAt, Runs = [.. indexRuns] });
        return 0;
    }

    private static ChapterRecord[] BuildChapters(
        string[] fixturePaths,
        FixtureChapter[] fixtures,
        IReadOnlyList<Chapter> chapters)
    {
        Dictionary<int, List<KeyedRecord>> keyedBySpine = [];
        foreach (ChapterBlock block in ChapterBlockPlanner.Plan(chapters))
        {
            foreach (KeyedSentence sentence in block.Sentences)
            {
                if (sentence.Key is null)
                {
                    continue;
                }

                if (!keyedBySpine.TryGetValue(block.SpineIndex, out List<KeyedRecord>? keyed))
                {
                    keyed = [];
                    keyedBySpine[block.SpineIndex] = keyed;
                }

                keyed.Add(new KeyedRecord
                {
                    Text = sentence.Text,
                    SpineIndex = sentence.Span.SpineIndex,
                    CharStart = sentence.Span.CharStart,
                    CharEnd = sentence.Span.CharEnd,
                });
            }
        }

        ChapterRecord[] records = new ChapterRecord[fixtures.Length];
        for (int index = 0; index < fixtures.Length; index++)
        {
            records[index] = new ChapterRecord
            {
                Fixture = fixturePaths[index],
                SourceSpine = fixtures[index].SourceSpine,
                Title = fixtures[index].Title,
                Index = index,
                Keyed = keyedBySpine.TryGetValue(index, out List<KeyedRecord>? keyed)
                    ? [.. keyed]
                    : [],
            };
        }

        return records;
    }

    private static SpanRecord ToSpan(SourceSpan span) => new()
    {
        SpineIndex = span.SpineIndex,
        CharStart = span.CharStart,
        CharEnd = span.CharEnd,
    };
}
