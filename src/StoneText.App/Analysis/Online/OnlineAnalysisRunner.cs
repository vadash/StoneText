using System.Diagnostics;
using System.Text.Json;
using Serilog;
using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis.Online;

/// <summary>Online run settings: the entries location, stage parallelism, QA toggle, wire streaming.</summary>
public sealed record OnlineAnalysisOptions(
    string AppDirectory,
    int MaxConcurrency,
    bool UseQa = true,
    bool Streaming = false);

/// <summary>
/// The live online pipeline over the credential entries: one sentence stream feeds extract
/// blocks and assign blocks, extract elects the roster, auto-merge absorbs duplicates, assign
/// with QA attributes every sentence, and only characters with spans cross the seam downstream.
/// Entry or block failures surface naming the entry and the block.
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

        List<SplitSentence> sentences = SplitChapters(chapters);
        IReadOnlyList<SplitBlock> extractBlocks = SentenceSplitter.SplitIntoBlocks(
            sentences, SentenceSplitter.BlockTargetTokens, SentenceSplitter.BlockHardCapTokens);
        Log.Information(
            "Online pipeline {OnlineEvent}: {Sentences} sentences in {ExtractBlocks} extract blocks; cap {Concurrency}, QA {UseQa}, streaming {Streaming}.",
            "pipeline-start",
            sentences.Count,
            extractBlocks.Count,
            cap,
            options.UseQa,
            options.Streaming);
        IReadOnlyList<OnlineCharacter> extracted =
            await ExtractAsync(wire, extractBlocks, options, cap, progress, cancellationToken).ConfigureAwait(false);
        Log.Information(
            "Online pipeline {OnlineEvent}: {Characters} characters from {Blocks} extract blocks.",
            "extract-complete",
            extracted.Count,
            extractBlocks.Count);
        if (extracted.Count == 0)
        {
            throw new AnalysisFailedException(
                "Online analysis found no speaking characters across "
                + extractBlocks.Count
                + " extract blocks starting at 'extract/block-0'.",
                AnalysisFailureKind.WorkerReported);
        }

        string fullText = string.Join("\n", sentences.Select(sentence => sentence.Text));
        IReadOnlyList<OnlineCharacter> culled = extractBlocks.Count > 1
            ? FrequencyCull.Cull(extracted, fullText)
            : extracted;
        IReadOnlyList<OnlineCharacter> merged = await MergeAsync(wire, culled, fullText, options, progress, cancellationToken)
            .ConfigureAwait(false);
        Log.Information(
            "Online pipeline {OnlineEvent}: {Input} input characters, {Merged} after merge.",
            "merge-complete",
            culled.Count,
            merged.Count);
        List<OnlineCharacter> roster = DedupeRoster(merged);
        IReadOnlyDictionary<int, string> speakerBySentence =
            await AssignAsync(wire, sentences, roster, options, progress, cancellationToken).ConfigureAwait(false);
        try
        {
            AnalysisResult result = OnlineAttribution.Build(sentences, roster, speakerBySentence);
            Log.Information(
                "Online pipeline {OnlineEvent}: {ElapsedMs} ms, roster {Roster}, {AttributedSentences} attributed sentences, {Characters} characters, {UnknownSpans} unknown spans.",
                "pipeline-complete",
                elapsed.ElapsedMilliseconds,
                roster.Count,
                result.Characters.Sum(character => character.PassageCount),
                result.Characters.Count,
                result.UnknownSpans.Count);
            return result;
        }
        catch (NoAttributionException)
        {
            throw new AnalysisFailedException(
                "Online analysis attributed no sentences to any character starting at 'assign/block-0'.",
                AnalysisFailureKind.WorkerReported);
        }
    }

    private static List<SplitSentence> SplitChapters(IReadOnlyList<Chapter> chapters)
    {
        List<SplitSentence> sentences = [];
        foreach (Chapter chapter in chapters)
        {
            foreach (SplitSentence sentence in SentenceSplitter.SplitIntoSentences(chapter.Text, chapter.ParagraphBreaks))
            {
                sentences.Add(sentence with
                {
                    Span = new SourceSpan(
                        chapter.SpineIndex,
                        chapter.SourceHref,
                        sentence.Span.CharStart,
                        sentence.Span.CharEnd),
                });
            }
        }

        return sentences;
    }

    private static async Task<IReadOnlyList<OnlineCharacter>> ExtractAsync(
        OnlineWireClient wire,
        IReadOnlyList<SplitBlock> blocks,
        OnlineAnalysisOptions options,
        int cap,
        IProgress<WorkerProtocol.AnalysisProgress>? progress,
        CancellationToken cancellationToken)
    {
        var perBlock = new List<OnlineCharacter>?[blocks.Count];
        int done = 0;
        await Parallel.ForEachAsync(
            blocks.Select((block, index) => (block, index)),
            new ParallelOptions { MaxDegreeOfParallelism = cap, CancellationToken = cancellationToken },
            async (entry, token) =>
            {
                string text = string.Join("\n", entry.block.Sentences.Select(sentence => sentence.Text));
                string json = await wire.ChatAsync(
                    ExtractPrompt.BuildExtractPrompt(text),
                    "extract/block-" + entry.index,
                    null,
                    options.Streaming,
                    token).ConfigureAwait(false);
                perBlock[entry.index] = ParseExtractCharacters(json, "extract/block-" + entry.index, entry.block);
                int finished = Interlocked.Increment(ref done);
                progress?.Report(new WorkerProtocol.AnalysisProgress(
                    finished * 40 / Math.Max(1, blocks.Count),
                    "extract " + finished + "/" + blocks.Count));
            }).ConfigureAwait(false);

        return perBlock.SelectMany(characters => characters ?? []).ToList();
    }

    private static List<OnlineCharacter> ParseExtractCharacters(string json, string blockName, SplitBlock block)
    {
        int[] blockChapters = block.Sentences
            .Select(sentence => sentence.Span.SpineIndex)
            .Distinct()
            .ToArray();
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("characters", out JsonElement characters)
                || characters.ValueKind != JsonValueKind.Array)
            {
                Log.Warning(
                    "Online analysis {OnlineEvent}: block {BlockName} returned an unusable characters payload; treating it as empty.",
                    "extract-block-malformed",
                    blockName);
                return [];
            }

            List<OnlineCharacter> roster = [];
            foreach (JsonElement character in characters.EnumerateArray())
            {
                if (character.ValueKind != JsonValueKind.Object
                    || !character.TryGetProperty("canonicalName", out JsonElement name)
                    || name.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(name.GetString()))
                {
                    continue;
                }

                List<string> variations = [];
                if (character.TryGetProperty("variations", out JsonElement rawVariations)
                    && rawVariations.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement variation in rawVariations.EnumerateArray())
                    {
                        if (variation.ValueKind == JsonValueKind.String
                            && !string.IsNullOrWhiteSpace(variation.GetString()))
                        {
                            variations.Add(variation.GetString()!);
                        }
                    }
                }

                string gender = "unknown";
                if (character.TryGetProperty("gender", out JsonElement rawGender)
                    && rawGender.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(rawGender.GetString()))
                {
                    gender = rawGender.GetString()!;
                }

                bool viewpoint = character.TryGetProperty("viewpoint", out JsonElement rawViewpoint)
                    && rawViewpoint.ValueKind == JsonValueKind.True;
                roster.Add(new OnlineCharacter(name.GetString()!, NameBlocklist.Strip(variations), gender)
                {
                    ViewpointChapters = viewpoint ? blockChapters : [],
                });
            }

            return roster;
        }
        catch (JsonException exception)
        {
            Log.Warning(
                exception,
                "Online analysis {OnlineEvent}: block {BlockName} returned malformed JSON; treating it as empty.",
                "extract-block-malformed",
                blockName);
            return [];
        }
    }

    private static async Task<IReadOnlyList<OnlineCharacter>> MergeAsync(
        OnlineWireClient wire,
        IReadOnlyList<OnlineCharacter> extracted,
        string chapterText,
        OnlineAnalysisOptions options,
        IProgress<WorkerProtocol.AnalysisProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (extracted.Count > 1)
        {
            progress?.Report(new WorkerProtocol.AnalysisProgress(45, "merge vote 0/5"));
        }
        else
        {
            progress?.Report(new WorkerProtocol.AnalysisProgress(45, "merge"));
        }
        int votes = 0;
        double? fixedTemperature = wire.FixedTemperature;
        IReadOnlyList<OnlineCharacter> merged = await MergeVoting.MergeAsync(
            extracted,
            RunnerTransport,
            options.MaxConcurrency,
            fixedTemperature,
            (attempt, ok, survivors) =>
            {
                if (!ok)
                {
                    Log.Warning(
                        "Online analysis {OnlineEvent}: merge vote {Attempt} failed; a replacement vote continues.",
                        "merge-vote-failed",
                        attempt);
                }
                progress?.Report(new WorkerProtocol.AnalysisProgress(
                    45,
                    "merge vote " + Math.Min(survivors, 5) + "/5"
                        + (ok ? "" : " (vote " + attempt + " failed, replacing)")));
            },
            cancellationToken,
            chapterText).ConfigureAwait(false);
        return merged;

        Task<string?> RunnerTransport(IReadOnlyList<OnlinePromptMessage> prompt, double temp)
        {
            int number = Interlocked.Increment(ref votes);
            return wire.ChatAsync(
                prompt,
                "merge/vote-" + number,
                fixedTemperature ?? temp,
                options.Streaming,
                cancellationToken)!;
        }
    }


    private static List<OnlineCharacter> DedupeRoster(IReadOnlyList<OnlineCharacter> roster)
    {
        var merged = new List<OnlineCharacter>();
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (OnlineCharacter character in roster)
        {
            string identity = RosterIdentity(character.CanonicalName);
            if (!indexByName.TryGetValue(identity, out int index))
            {
                var variations = new List<string>(character.Variations.Count);
                foreach (string variation in character.Variations)
                {
                    AdoptVariation(variations, variation, identity);
                }

                indexByName[identity] = merged.Count;
                merged.Add(character with { CanonicalName = identity, Variations = variations });
                continue;
            }

            OnlineCharacter keep = merged[index];
            List<string> mergedVariations = [.. keep.Variations];
            AdoptVariation(mergedVariations, character.CanonicalName, identity);
            foreach (string variation in character.Variations)
            {
                AdoptVariation(mergedVariations, variation, identity);
            }

            string gender = keep.Gender == "unknown" ? character.Gender : keep.Gender;
            merged[index] = keep with
            {
                Variations = mergedVariations,
                Gender = gender,
                ViewpointChapters = OnlineCharacter.UnionViewpointChapters(
                    keep.ViewpointChapters,
                    character.ViewpointChapters),
            };
        }

        return merged;
    }

    /// <summary>
    /// The roster identity of a canonical name: a trailing "_" plus digits marks a numbered
    /// split of the same character, so "Domina_1" and "Domina_2" share the identity "Domina"
    /// and must collapse to one roster entry and one speaker code.
    /// </summary>
    private static string RosterIdentity(string canonicalName)
    {
        int split = canonicalName.LastIndexOf('_');
        if (split <= 0 || split == canonicalName.Length - 1)
        {
            return canonicalName;
        }

        for (int index = split + 1; index < canonicalName.Length; index++)
        {
            if (!char.IsAsciiDigit(canonicalName[index]))
            {
                return canonicalName;
            }
        }

        return canonicalName[..split];
    }

    /// <summary>
    /// Keeps a surface form only when it is not a numbered split of the identity itself, so the
    /// collapsed roster never advertises "Domina_1" or "Domina_2" as a separate alias.
    /// </summary>
    private static void AdoptVariation(List<string> variations, string variation, string identity)
    {
        if (variation != identity && RosterIdentity(variation) == identity)
        {
            return;
        }

        if (!variations.Contains(variation, StringComparer.Ordinal))
        {
            variations.Add(variation);
        }
    }

    /// <summary>
    /// Attributes every block one at a time in block order: the provider serializes
    /// concurrent calls against the same entry slot queue-side, so parallel dispatch
    /// only inflates per-call latency without shortening the wall clock. Extract and
    /// merge keep the configured cap; only assign goes single-flight.
    /// </summary>
    private static async Task<IReadOnlyDictionary<int, string>> AssignAsync(
        OnlineWireClient wire,
        IReadOnlyList<SplitSentence> sentences,
        IReadOnlyList<OnlineCharacter> roster,
        OnlineAnalysisOptions options,
        IProgress<WorkerProtocol.AnalysisProgress>? progress,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> nameToCode = OnlineAttribution.NameToCode(roster);
        IReadOnlyList<SplitBlock> blocks = SentenceSplitter.SplitIntoBlocks(
            sentences, SentenceSplitter.BlockTargetTokens, SentenceSplitter.BlockHardCapTokens);
        var perBlock = new IReadOnlyDictionary<int, string>?[blocks.Count];
        for (int index = 0; index < blocks.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SplitBlock block = blocks[index];
            int start = block.SentenceStartIndex;
            IReadOnlyList<string> overlap = sentences
                .Take(start)
                .TakeLast(SentenceSplitter.OverlapSentenceCount)
                .Select(sentence => sentence.Text)
                .ToArray();
            IReadOnlyList<string> blockTexts = block.Sentences
                .Select(sentence => sentence.Text)
                .ToArray();
            IReadOnlyList<bool> assignable = block.Sentences
                .Select(sentence => sentence.Assignable)
                .ToArray();
            IReadOnlySet<int> chapters = block.Sentences
                .Select(sentence => sentence.Span.SpineIndex)
                .ToHashSet();
            IReadOnlyDictionary<int, string> assignments = await AssignWithQa.AssignBlockAsync(
                roster,
                nameToCode,
                blockTexts,
                start,
                overlap,
                Transport,
                options.UseQa,
                blockIndex: index,
                assignable: assignable,
                chapters: chapters).ConfigureAwait(false);
            perBlock[index] = assignments;
            if (assignments.Count == 0 && assignable.Contains(true))
            {
                Log.Warning(
                    "Online analysis {OnlineEvent}: block {BlockName} returned no assignments for {SentenceCount} sentences; those sentences stay unattributed.",
                    "assign-block-empty",
                    "assign/block-" + index,
                    block.Sentences.Count);
            }
            progress?.Report(new WorkerProtocol.AnalysisProgress(
                50 + (index + 1) * 50 / Math.Max(1, blocks.Count),
                "assign " + (index + 1) + "/" + blocks.Count));

            Task<string?> Transport(IReadOnlyList<OnlinePromptMessage> prompt, string stage)
            {
                string blockName = stage == "qa"
                    ? "assign/block-" + index + "/qa"
                    : "assign/block-" + index;
                return wire.ChatAsync(
                    prompt,
                    blockName,
                    null,
                    options.Streaming,
                    cancellationToken)!;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();

        var speakerBySentence = new Dictionary<int, string>();
        foreach (IReadOnlyDictionary<int, string>? block in perBlock)
        {
            if (block is null)
            {
                continue;
            }

            foreach ((int sentenceIndex, string code) in block)
            {
                speakerBySentence[sentenceIndex] = code;
            }
        }

        Log.Information(
            "Online pipeline {OnlineEvent}: {AttributedSentences} attributed sentences across {Blocks} assign blocks.",
            "assign-complete",
            speakerBySentence.Count,
            blocks.Count);
        return speakerBySentence;
    }
}
