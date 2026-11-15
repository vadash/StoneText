using System.Text.Json;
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
    private readonly Func<int, string, OnlineWireClient> _createClient =
        createClient ?? throw new ArgumentNullException(nameof(createClient));

    /// <summary>
    /// Analyzes the included chapters through the live wire into review rows. Sentence codes
    /// never leave this module: downstream sees only characters with source spans.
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
        using OnlineWireClient wire = _createClient(cap, options.AppDirectory);

        IReadOnlyList<SplitSentence> sentences = SplitChapters(chapters);
        IReadOnlyList<SplitBlock> extractBlocks = SentenceSplitter.SplitIntoBlocks(
            sentences, SentenceSplitter.BlockTargetTokens, SentenceSplitter.BlockHardCapTokens);
        IReadOnlyList<OnlineCharacter> extracted =
            await ExtractAsync(wire, extractBlocks, options, cap, progress, cancellationToken).ConfigureAwait(false);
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
        IReadOnlyList<OnlineCharacter> merged = await MergeAsync(wire, culled, options, progress, cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<OnlineCharacter> roster = DedupeRoster(merged);
        IReadOnlyDictionary<int, string> speakerBySentence =
            await AssignAsync(wire, sentences, roster, options, progress, cancellationToken).ConfigureAwait(false);
        return BuildResult(sentences, roster, speakerBySentence);
    }

    private static List<SplitSentence> SplitChapters(IReadOnlyList<Chapter> chapters)
    {
        List<SplitSentence> sentences = [];
        foreach (Chapter chapter in chapters)
        {
            foreach (SplitSentence sentence in SentenceSplitter.SplitIntoSentences(chapter.Text, chapter.ParagraphBreaks))
            {
                sentences.Add(new SplitSentence(
                    sentence.Text,
                    new SourceSpan(
                        chapter.SpineIndex,
                        chapter.SourceHref,
                        sentence.Span.CharStart,
                        sentence.Span.CharEnd)));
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
                perBlock[entry.index] = ParseExtractCharacters(json);
                int finished = Interlocked.Increment(ref done);
                progress?.Report(new WorkerProtocol.AnalysisProgress(
                    finished * 40 / Math.Max(1, blocks.Count),
                    "extract " + finished + "/" + blocks.Count));
            }).ConfigureAwait(false);

        return perBlock.SelectMany(characters => characters ?? []).ToList();
    }

    private static List<OnlineCharacter> ParseExtractCharacters(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("characters", out JsonElement characters)
                || characters.ValueKind != JsonValueKind.Array)
            {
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

                roster.Add(new OnlineCharacter(name.GetString()!, variations, gender));
            }

            return roster;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task<IReadOnlyList<OnlineCharacter>> MergeAsync(
        OnlineWireClient wire,
        IReadOnlyList<OnlineCharacter> extracted,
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
            (attempt, ok, survivors) => progress?.Report(new WorkerProtocol.AnalysisProgress(
                45,
                "merge vote " + Math.Min(survivors, 5) + "/5" + (ok ? "" : " (vote " + attempt + " failed, replacing)"))),
            cancellationToken).ConfigureAwait(false);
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
            if (!indexByName.TryGetValue(character.CanonicalName, out int index))
            {
                indexByName[character.CanonicalName] = merged.Count;
                merged.Add(character);
                continue;
            }

            OnlineCharacter keep = merged[index];
            List<string> variations = [.. keep.Variations];
            foreach (string variation in character.Variations)
            {
                if (!variations.Contains(variation, StringComparer.Ordinal))
                {
                    variations.Add(variation);
                }
            }

            string gender = keep.Gender == "unknown" ? character.Gender : keep.Gender;
            merged[index] = keep with { Variations = variations, Gender = gender };
        }

        return merged;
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
        Dictionary<string, string> nameToCode = roster
            .Select((character, index) => (character.CanonicalName, Code: "S" + (index + 1).ToString("D3")))
            .ToDictionary(entry => entry.CanonicalName, entry => entry.Code, StringComparer.Ordinal);
        Dictionary<string, string> codeToName = nameToCode
            .ToDictionary(entry => entry.Value, entry => entry.Key, StringComparer.Ordinal);
        IReadOnlyList<SplitBlock> blocks = SentenceSplitter.SplitIntoBlocks(
            sentences, SentenceSplitter.BlockTargetTokens, SentenceSplitter.BlockHardCapTokens);
        var perBlock = new IReadOnlyList<AssignedSentence>?[blocks.Count];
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
            perBlock[index] = await AssignWithQa.AssignBlockAsync(
                roster,
                nameToCode,
                codeToName,
                blockTexts,
                start,
                overlap,
                Transport,
                options.UseQa).ConfigureAwait(false);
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

        return perBlock
            .SelectMany(block => block ?? [])
            .ToDictionary(assignment => assignment.SentenceIndex, assignment => assignment.Speaker);
    }

    private static AnalysisResult BuildResult(
        IReadOnlyList<SplitSentence> sentences,
        IReadOnlyList<OnlineCharacter> roster,
        IReadOnlyDictionary<int, string> speakerBySentence)
    {
        IReadOnlyDictionary<string, IReadOnlyList<SourceSpan>> attribution =
            AttributionAdapter.AttachSpeakers(sentences, speakerBySentence);
        if (!attribution.Any(entry => entry.Key != AssignWithQa.Narrator))
        {
            throw new AnalysisFailedException(
                "Online analysis attributed no sentences to any character starting at 'assign/block-0'.",
                AnalysisFailureKind.WorkerReported);
        }

        Dictionary<string, OnlineCharacter> byName = roster
            .ToDictionary(character => character.CanonicalName, StringComparer.Ordinal);
        var characters = attribution
            .Where(entry => entry.Key != AssignWithQa.Narrator)
            .Select(entry =>
            {
                byName.TryGetValue(entry.Key, out OnlineCharacter? character);
                return new
                {
                    character_id = entry.Key,
                    display_name = entry.Key,
                    passage_count = entry.Value.Count,
                    aliases = character is null
                        ? []
                        : character.Variations.Where(variation => variation != entry.Key).ToArray(),
                    samples = speakerBySentence
                        .Where(assignment => assignment.Value == entry.Key)
                        .OrderBy(assignment => assignment.Key)
                        .Take(3)
                        .Select(assignment => sentences[assignment.Key].Text)
                        .ToArray(),
                    spans = entry.Value
                        .Select(span => new
                        {
                            spine_index = span.SpineIndex,
                            source_href = span.SourceHref,
                            char_start = span.CharStart,
                            char_end = span.CharEnd,
                        })
                        .ToArray(),
                    pronouns = PronounsFor(character?.Gender),
                };
            })
            .ToArray();
        attribution.TryGetValue(AssignWithQa.Narrator, out IReadOnlyList<SourceSpan>? narratorSpans);
        var payload = new
        {
            characters,
            unknown_spans = (narratorSpans ?? [])
                .Select(span => new
                {
                    spine_index = span.SpineIndex,
                    source_href = span.SourceHref,
                    char_start = span.CharStart,
                    char_end = span.CharEnd,
                })
                .ToArray(),
        };
        return AnalysisResult.FromJson(JsonSerializer.Serialize(payload), "online-analysis");
    }

    /// <summary>
    /// The online gender tag in the pronoun-evidence shape the review seam already reads:
    /// one counting surface in the tag's family, empty when the tag names no family. Counts
    /// decide presence only, never confidence, so a single count carries the whole tag.
    /// </summary>
    private static Dictionary<string, int> PronounsFor(string? gender)
    {
        if (string.Equals(gender, "male", StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, int> { ["he"] = 1 };
        if (string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, int> { ["she"] = 1 };
        return [];
    }
}
