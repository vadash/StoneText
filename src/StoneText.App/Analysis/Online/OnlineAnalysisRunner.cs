using System.Diagnostics;
using Serilog;
using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis.Online;

/// <summary>Online run settings: the entries location, stage parallelism, wire streaming.</summary>
public sealed record OnlineAnalysisOptions(
    string AppDirectory,
    int MaxConcurrency,
    bool Streaming = false);

/// <summary>
/// The live online pipeline over the credential entries: one Stage 1 call per keyed chapter block
/// finds the block-local speakers and assigns each keyed utterance. Proper-name speakers with at
/// least one assignment become review rows, and unattributed keyed utterances become unknown
/// spans. Entry or block failures surface naming the entry and the block.
/// </summary>
public sealed class OnlineAnalysisRunner(Func<int, string, OnlineWireClient> createClient)
{
    private static readonly ILogger Log = Serilog.Log.ForContext<OnlineAnalysisRunner>();
    private readonly Func<int, string, OnlineWireClient> _createClient =
        createClient ?? throw new ArgumentNullException(nameof(createClient));

    /// <summary>
    /// Analyzes the included chapters through the live wire into review rows. Sentence codes
    /// never leave the online pipeline: downstream sees only characters with source spans.
    /// </summary>
    public async Task<AnalysisResult> AnalyzeAsync(
        IReadOnlyList<Chapter> chapters,
        OnlineAnalysisOptions options,
        IProgress<WorkerProtocol.AnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chapters);
        ArgumentNullException.ThrowIfNull(options);
        int cap = Math.Max(1, options.MaxConcurrency);
        var elapsed = Stopwatch.StartNew();
        using OnlineWireClient wire = _createClient(cap, options.AppDirectory);

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan(chapters);
        int keyedSentences = blocks.Sum(
            block => block.Sentences.Count(sentence => sentence.Key is not null));
        Log.Information(
            "Online pipeline {OnlineEvent}: stage 1 over {Blocks} blocks and {KeyedSentences} keyed sentences; cap {Concurrency}, streaming {Streaming}.",
            "pipeline-start",
            blocks.Count,
            keyedSentences,
            cap,
            options.Streaming);

        Dictionary<int, StageOneResult> responses = [];
        int completed = 0;
        foreach (ChapterBlock block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block.Sentences.Any(sentence => sentence.Key is not null))
            {
                string blockName = "stage1/block-" + block.BlockIndex;
                string json = await wire.ChatAsync(
                    StageOnePrompt.BuildMessages(block),
                    blockName,
                    null,
                    options.Streaming,
                    cancellationToken).ConfigureAwait(false);
                responses[block.BlockIndex] = StageOneResult.Parse(json, blockName);
            }

            completed++;
            progress?.Report(new WorkerProtocol.AnalysisProgress(
                completed * 100 / Math.Max(1, blocks.Count),
                "stage 1 " + completed + "/" + blocks.Count));
        }

        AnalysisResult result = StageOneProjection.Project(blocks, responses).Result;
        Log.Information(
            "Online pipeline {OnlineEvent}: {ElapsedMs} ms, stage 1 produced {Characters} characters and {UnknownSpans} unknown spans across {Blocks} blocks.",
            "pipeline-complete",
            elapsed.ElapsedMilliseconds,
            result.Characters.Count,
            result.UnknownSpans.Count,
            blocks.Count);
        return result;
    }
}
