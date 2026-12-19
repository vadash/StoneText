using System.Diagnostics;
using Serilog;
using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis.Online;

/// <summary>Online run settings: the entries location, stage parallelism, wire streaming.</summary>
public sealed record OnlineAnalysisOptions(
    string AppDirectory,
    int MaxConcurrency,
    bool Streaming = true);

/// <summary>
/// The live online pipeline over the credential entries: one Stage 1 call per keyed chapter block
/// finds the block-local speakers and assigns each keyed utterance. Proper-name speakers with at
/// least one assignment become review rows, N-coded narrator sentences are dropped, and
/// unattributed keyed utterances become unknown spans. A reply that fails parsing or the coverage
/// gate is retried once with the same prompt;
/// a block that still fails becomes unknown spans and is recorded on the result. A terminal wire
/// failure (no usable entry remains) fails that block instead of aborting the wave; retryable
/// failures and 429 cooldowns stay inside the wire until an entry answers or the run is cancelled.
/// Deterministic exact-name folding then feeds grounded Stage 2 linking, and the final Review
/// projection elects names and aliases.
/// </summary>
public sealed class OnlineAnalysisRunner(Func<int, string, OnlineWireClient> createClient)
{
    private const int SeedWaveChapters = 4;
    private const int WaveChapters = 8;
    private static readonly ILogger Log = Serilog.Log.ForContext<OnlineAnalysisRunner>();
    private readonly Func<int, string, OnlineWireClient> _createClient =
        createClient ?? throw new ArgumentNullException(nameof(createClient));

    /// <summary>
    /// Analyzes the included chapters through the live wire into review rows. Chapters run in
    /// spine-ordered waves: a four-chapter seed wave, then waves of eight, and each chapter's
    /// sub-blocks run in order. Sentence codes never
    /// leave the online pipeline: downstream sees only characters with source spans. A failed
    /// block contributes only its keyed sentences as unknown spans.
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

        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan(chapters, wire.MaxInputTokens);
        int keyedSentences = blocks.Sum(
            block => block.Sentences.Count(sentence => sentence.Key is not null));
        Log.Information(
            "Online pipeline {OnlineEvent}: stage 1 over {Blocks} blocks and {KeyedSentences} keyed sentences; cap {Concurrency}, streaming {Streaming}.",
            "pipeline-start",
            blocks.Count,
            keyedSentences,
            cap,
            options.Streaming);

        Dictionary<int, List<ChapterBlock>> blocksBySpine = [];
        foreach (ChapterBlock block in blocks)
        {
            if (!blocksBySpine.TryGetValue(block.SpineIndex, out List<ChapterBlock>? chapterBlocks))
            {
                chapterBlocks = [];
                blocksBySpine[block.SpineIndex] = chapterBlocks;
            }

            chapterBlocks.Add(block);
        }

        ChapterPlan[] chapterOrder = chapters
            .OrderBy(chapter => chapter.SpineIndex)
            .DistinctBy(chapter => chapter.SpineIndex)
            .Select(chapter => new ChapterPlan(
                chapter.SpineIndex,
                blocksBySpine.TryGetValue(chapter.SpineIndex, out List<ChapterBlock>? chapterBlocks)
                    ? chapterBlocks
                    : []))
            .ToArray();

        int completedBlocks = 0;
        int completedChapters = 0;
        object progressGate = new();
        string lastStageOne = "";
        const int StageOneShare = 85;

        void Report()
        {
            lock (progressGate)
            {
                int doneBlocks = Volatile.Read(ref completedBlocks);
                int doneChapters = Volatile.Read(ref completedChapters);
                string stage = "stage 1 " + doneBlocks + "/" + blocks.Count + " blocks, "
                    + doneChapters + "/" + chapterOrder.Length + " chapters";
                lastStageOne = stage;
                progress?.Report(new WorkerProtocol.AnalysisProgress(
                    doneBlocks * StageOneShare / Math.Max(1, blocks.Count),
                    stage));
            }
        }

        async Task<ChapterOutcome> ProcessChapterAsync(
            ChapterPlan chapter,
            StageOneCastContext? castContext,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Dictionary<int, StageOneResult> replies = [];
            HashSet<int> failed = [];
            for (int index = 0; index < chapter.Blocks.Count; index++)
            {
                ChapterBlock block = chapter.Blocks[index];
                token.ThrowIfCancellationRequested();
                if (block.Sentences.Any(sentence => sentence.Key is not null))
                {
                    StageOneCastContext? blockCast = index == 0
                        ? castContext
                        : new StageOneCastContext(
                            castContext?.KnownCast ?? [],
                            [],
                            StageOneCast.BuildSceneCast(chapter.Blocks[index - 1], replies));
                    string blockName = "stage1/block-" + block.BlockIndex;
                    IReadOnlyList<OnlinePromptMessage> messages = StageOnePrompt.BuildMessages(
                        block,
                        blockCast,
                        grounded: !wire.ThinkingEnabled);
                    StageOneResult? accepted = null;
                    bool wireFailed = false;
                    for (int attempt = 0; attempt < 2 && accepted is null; attempt++)
                    {
                        try
                        {
                            string json = await wire.ChatAsync(
                                messages,
                                blockName,
                                null,
                                options.Streaming,
                                token).ConfigureAwait(false);
                            accepted = Accepted(json, block, blockName);
                        }
                        catch (AnalysisFailedException failure)
                        {
                            wireFailed = true;
                            Log.Warning(
                                "Online pipeline {OnlineEvent}: block {Block} failed Stage 1 with no usable wire entry: {Message}; its keyed sentences become unknown spans.",
                                "stage1-wire-failed",
                                blockName,
                                failure.Message);
                            break;
                        }
                    }

                    if (accepted is null)
                    {
                        if (!wireFailed)
                        {
                            Log.Warning(
                                "Online pipeline {OnlineEvent}: block {Block} failed Stage 1 after a retry; its keyed sentences become unknown spans.",
                                "stage1-block-failed",
                                blockName);
                        }

                        failed.Add(block.BlockIndex);
                    }
                    else
                    {
                        replies[block.BlockIndex] = accepted;
                    }
                }

                Interlocked.Increment(ref completedBlocks);
                Report();
            }

            Interlocked.Increment(ref completedChapters);
            Report();
            return new ChapterOutcome(replies, failed);
        }

        Dictionary<int, StageOneResult> responses = [];
        List<FailedAnalysisBlock> failedBlocks = [];
        List<StageOneCastActor> castActors = [];
        StageOneCastContext? castContext = null;
        int waveStart = 0;
        int waveLength = Math.Min(SeedWaveChapters, chapterOrder.Length);
        while (waveStart < chapterOrder.Length)
        {
            ChapterOutcome[] outcomes = new ChapterOutcome[waveLength];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, waveLength),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = cap,
                    CancellationToken = cancellationToken,
                },
                async (offset, token) =>
                {
                    outcomes[offset] = await ProcessChapterAsync(
                        chapterOrder[waveStart + offset],
                        castContext,
                        token).ConfigureAwait(false);
                }).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            StageOneChapterCast[] waveChapters = new StageOneChapterCast[waveLength];
            List<StageOneCastActor> waveActors = [];
            for (int offset = 0; offset < waveLength; offset++)
            {
                ChapterPlan chapter = chapterOrder[waveStart + offset];
                ChapterOutcome outcome = outcomes[offset];
                foreach (ChapterBlock block in chapter.Blocks)
                {
                    if (outcome.Replies.TryGetValue(block.BlockIndex, out StageOneResult? reply))
                    {
                        responses[block.BlockIndex] = reply;
                        waveActors.AddRange(StageOneCast.ActiveSpeakers(block, reply));
                    }
                    else if (outcome.Failed.Contains(block.BlockIndex))
                    {
                        failedBlocks.Add(new FailedAnalysisBlock(block.SpineIndex, block.BlockIndex));
                    }
                }

                waveChapters[offset] = new StageOneChapterCast(
                    chapter.SpineIndex,
                    chapter.Blocks,
                    outcome.Replies,
                    outcome.Failed);
            }

            castActors.AddRange(waveActors);
            castContext = new StageOneCastContext(
                StageOneCast.BuildKnownCast(castActors),
                StageOneCast.BuildRecentCast(waveChapters),
                []);
            waveStart += waveLength;
            waveLength = Math.Min(WaveChapters, chapterOrder.Length - waveStart);
        }

        StageOneLocalResult local = StageOneProjection.Build(blocks, responses);
        IReadOnlyList<SpeakerCluster> clusters = SpeakerClusters.Fold(local.Occurrences);
        bool stageTwoReported = false;
        clusters = await GroundedLinker.LinkAsync(
            clusters,
            wire,
            options.Streaming,
            (done, total) =>
            {
                stageTwoReported = true;
                progress?.Report(new WorkerProtocol.AnalysisProgress(
                    StageOneShare + done * (100 - StageOneShare) / total,
                    "stage 2 " + done + "/" + total + " batches"));
            },
            cancellationToken).ConfigureAwait(false);
        if (!stageTwoReported && progress is not null)
        {
            string stage;
            lock (progressGate)
            {
                stage = lastStageOne;
            }

            progress.Report(new WorkerProtocol.AnalysisProgress(100, stage));
        }

        int firstKeyedBlock = blocks
            .Where(block => block.Sentences.Any(sentence => sentence.Key is not null))
            .Select(block => block.BlockIndex)
            .DefaultIfEmpty(0)
            .First();
        int keyedBlockCount = blocks.Count(
            block => block.Sentences.Any(sentence => sentence.Key is not null));
        bool allKeyedBlocksFailed = keyedBlockCount > 0 && failedBlocks.Count == keyedBlockCount;
        AnalysisResult result = allKeyedBlocksFailed
            ? AnalysisResult.FromRows([], local.UnknownSpans, failedBlocks: failedBlocks)
            : SpeakerClusters.Project(
                clusters,
                local.UnknownSpans,
                failedBlocks,
                firstKeyedBlock);
        Log.Information(
            "Online pipeline {OnlineEvent}: {ElapsedMs} ms, pipeline produced {Characters} characters, {UnknownSpans} unknown spans, and {NarratorSentences} narrator sentences across {Blocks} blocks.",
            "pipeline-complete",
            elapsed.ElapsedMilliseconds,
            result.Characters.Count,
            result.UnknownSpans.Count,
            local.NarratorSentences,
            blocks.Count);
        return result;
    }

    private static StageOneResult? Accepted(string json, ChapterBlock block, string blockName)
    {
        try
        {
            StageOneResult candidate = StageOneResult.Parse(json, blockName);
            return PassesGate(candidate, block) ? candidate : null;
        }
        catch (AnalysisFailedException failure)
            when (failure.Kind == AnalysisFailureKind.WorkerReported)
        {
            return null;
        }
    }

    /// <summary>
    /// The acceptance gate over one parsed reply: at least 90% of the returned assignment entries
    /// name a keyed line and carry "U", "N", or a declared speaker id, the valid assignments cover
    /// at least 50% of the block's keyed sentences, and a keyed block returns at least one entry.
    /// "U" and "N" are resolved codes, so an all-"U" or all-"N" reply passes when it covers the
    /// keyed sentences.
    /// </summary>
    private static bool PassesGate(StageOneResult reply, ChapterBlock block)
    {
        HashSet<string> declared = [.. reply.Speakers.Select(speaker => speaker.Id)];
        HashSet<string> keyedKeys = [.. block.Sentences
            .Where(sentence => sentence.Key is not null)
            .Select(sentence => sentence.Key!)];
        int returned = reply.Assignments.Count;
        int valid = reply.Assignments.Count(assignment =>
            keyedKeys.Contains(assignment.Key) && IsResolvedCode(assignment.Value, declared));
        int covered = 0;
        foreach (string key in keyedKeys)
        {
            if (reply.Assignments.TryGetValue(key, out string? code)
                && IsResolvedCode(code, declared))
            {
                covered++;
            }
        }

        return valid * 100 >= returned * 90
            && covered * 2 >= keyedKeys.Count
            && (keyedKeys.Count == 0 || returned > 0);
    }

    private static bool IsResolvedCode(string code, HashSet<string> declared) =>
        string.Equals(code, "U", StringComparison.Ordinal)
        || StageOneProjection.IsNarratorCode(code)
        || declared.Contains(code);

    /// <summary>One chapter's spine position and its planned blocks in block-index order.</summary>
    private sealed record ChapterPlan(
        int SpineIndex,
        IReadOnlyList<ChapterBlock> Blocks);

    /// <summary>One chapter's wave-local replies and failed block indices.</summary>
    private sealed record ChapterOutcome(
        IReadOnlyDictionary<int, StageOneResult> Replies,
        IReadOnlySet<int> Failed);
}
