using StoneText.App.Analysis;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// One declared block-local speaker with at least one assigned keyed sentence. The record keeps
/// every speaker, proper name or not, so a later stage can project descriptive, role, protagonist,
/// and system speakers without another wire call.
/// </summary>
internal sealed record StageOneOccurrence(
    int BlockIndex,
    int SpineIndex,
    string LocalId,
    string Name,
    IReadOnlyList<string> Aliases,
    string Gender,
    bool Viewpoint,
    IReadOnlyList<int> SentenceIndices,
    IReadOnlyList<string> Texts,
    IReadOnlyList<SourceSpan> Spans);

/// <summary>The projected review rows plus the retained local occurrences.</summary>
internal sealed record StageOneProjectionResult(
    AnalysisResult Result,
    IReadOnlyList<StageOneOccurrence> Occurrences);

/// <summary>
/// Projects the parsed Stage 1 replies into review rows and unknown spans. Only a proper-name
/// speaker with at least one assignment becomes a row; every keyed sentence that no declared
/// speaker owns becomes an unknown span. Names are made temporarily unique per name group with
/// a block suffix, and a same-block collision adds an ordinal, until #173 owns identity merging.
/// </summary>
internal static class StageOneProjection
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> NoPronouns =
        new Dictionary<string, IReadOnlyDictionary<string, int>>();

    private static readonly IReadOnlyDictionary<string, CastingPreference> NoOverrides =
        new Dictionary<string, CastingPreference>();

    public static StageOneProjectionResult Project(
        IReadOnlyList<ChapterBlock> blocks,
        IReadOnlyDictionary<int, StageOneResult> responses)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(responses);

        List<StageOneOccurrence> occurrences = [];
        List<SourceSpan> unknownSpans = [];
        bool anyAssigned = false;
        foreach (ChapterBlock block in blocks)
        {
            responses.TryGetValue(block.BlockIndex, out StageOneResult? response);
            Dictionary<string, StageOneSpeaker> declared = [];
            if (response is not null)
            {
                foreach (StageOneSpeaker speaker in response.Speakers)
                {
                    declared.TryAdd(speaker.Id, speaker);
                }
            }

            Dictionary<string, List<(int Offset, KeyedSentence Sentence)>> assigned = new(StringComparer.Ordinal);
            for (int offset = 0; offset < block.Sentences.Count; offset++)
            {
                KeyedSentence sentence = block.Sentences[offset];
                if (sentence.Key is null)
                {
                    continue;
                }

                if (response is null
                    || !response.Assignments.TryGetValue(sentence.Key, out string? code)
                    || string.Equals(code, "U", StringComparison.Ordinal)
                    || !declared.TryGetValue(code, out StageOneSpeaker? speaker))
                {
                    unknownSpans.Add(sentence.Span);
                    continue;
                }

                anyAssigned = true;
                if (!assigned.TryGetValue(speaker.Id, out List<(int Offset, KeyedSentence Sentence)>? sentences))
                {
                    sentences = [];
                    assigned[speaker.Id] = sentences;
                }

                sentences.Add((offset, sentence));
            }

            List<StageOneOccurrence> blockOccurrences = [];
            HashSet<string> emitted = new(StringComparer.Ordinal);
            foreach (StageOneSpeaker speaker in response?.Speakers ?? [])
            {
                if (!emitted.Add(speaker.Id)
                    || !assigned.TryGetValue(speaker.Id, out List<(int Offset, KeyedSentence Sentence)>? sentences))
                {
                    continue;
                }

                sentences.Sort((left, right) => left.Offset.CompareTo(right.Offset));
                blockOccurrences.Add(new StageOneOccurrence(
                    block.BlockIndex,
                    block.SpineIndex,
                    speaker.Id,
                    speaker.Name,
                    speaker.Aliases,
                    speaker.Gender,
                    speaker.Viewpoint,
                    sentences.Select(entry => block.SentenceStartIndex + entry.Offset).ToArray(),
                    sentences.Select(entry => entry.Sentence.Text).ToArray(),
                    sentences.Select(entry => entry.Sentence.Span).ToArray()));
            }

            blockOccurrences.Sort(
                (left, right) => left.SentenceIndices[0].CompareTo(right.SentenceIndices[0]));
            occurrences.AddRange(blockOccurrences);
        }

        if (!anyAssigned)
        {
            int firstBlock = blocks.Count > 0 ? blocks[0].BlockIndex : 0;
            throw new AnalysisFailedException(
                "Online analysis attributed no keyed sentence to any declared speaker starting at 'stage1/block-"
                    + firstBlock
                    + "'.",
                AnalysisFailureKind.WorkerReported);
        }

        List<StageOneOccurrence> proper = [.. occurrences.Where(occurrence => IsProperName(occurrence.Name))];
        Dictionary<string, int> nameCounts = new(StringComparer.Ordinal);
        Dictionary<(string Name, int BlockIndex), int> blockCounts = [];
        foreach (StageOneOccurrence occurrence in proper)
        {
            nameCounts[occurrence.Name] = nameCounts.GetValueOrDefault(occurrence.Name) + 1;
            (string, int) blockKey = (occurrence.Name, occurrence.BlockIndex);
            blockCounts[blockKey] = blockCounts.GetValueOrDefault(blockKey) + 1;
        }

        Dictionary<(string Name, int BlockIndex), int> ordinals = [];
        List<CharacterReview> rows = new(proper.Count);
        foreach (StageOneOccurrence occurrence in proper)
        {
            string characterId = occurrence.Name;
            if (nameCounts[occurrence.Name] > 1)
            {
                characterId += " (block " + (occurrence.BlockIndex + 1) + ")";
                (string, int) blockKey = (occurrence.Name, occurrence.BlockIndex);
                if (blockCounts[blockKey] > 1)
                {
                    int ordinal = ordinals.GetValueOrDefault(blockKey) + 1;
                    ordinals[blockKey] = ordinal;
                    characterId += " #" + ordinal;
                }
            }

            rows.Add(new CharacterReview(
                characterId,
                characterId,
                occurrence.SentenceIndices.Count,
                occurrence.Aliases
                    .Where(alias => !string.Equals(alias, occurrence.Name, StringComparison.Ordinal))
                    .ToArray(),
                occurrence.Texts.Take(3).ToArray(),
                occurrence.Spans,
                [characterId],
                NoPronouns,
                new Dictionary<string, string>(StringComparer.Ordinal) { [characterId] = occurrence.Gender },
                NoOverrides));
        }

        return new StageOneProjectionResult(AnalysisResult.FromRows(rows, unknownSpans), occurrences);
    }

    /// <summary>
    /// True when the name has one token that is not blocklisted and either carries an uppercase
    /// letter or is written in a caseless script. The first-person "U" code is never a name.
    /// </summary>
    private static bool IsProperName(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "U", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string rawToken in trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = TrimPunctuation(rawToken);
            if (token.Length == 0 || NameBlocklist.IsBlocked(token))
            {
                continue;
            }

            foreach (char character in token)
            {
                if (char.IsLetter(character)
                    && (char.IsUpper(character) || (!char.IsLower(character))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string TrimPunctuation(string token)
    {
        int start = 0;
        int end = token.Length;
        while (start < end && !char.IsLetterOrDigit(token[start]))
        {
            start++;
        }

        while (end > start && !char.IsLetterOrDigit(token[end - 1]))
        {
            end--;
        }

        return token[start..end];
    }
}
