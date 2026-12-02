using StoneText.App.Analysis;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// One declared block-local speaker with at least one assigned keyed sentence that the projection
/// retained. The record keeps the declared name, raw aliases for role proximity, and the cleaned
/// aliases the review row shows.
/// </summary>
internal sealed record StageOneOccurrence(
    int BlockIndex,
    int SpineIndex,
    string LocalId,
    string Name,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> CleanedAliases,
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
/// Projects the parsed Stage 1 replies into review rows and unknown spans. A system label folds
/// globally into one fixed-female row, the protagonist always becomes a row, and every other
/// speaker becomes a row only when it is a proper name or has at least two assigned passages in
/// its block; a bare role that survives gets a chapter suffix. Every keyed sentence that no
/// retained speaker owns becomes an unknown span. Proper names and the protagonist are made
/// temporarily unique per name group with a block suffix, and a same-block collision adds an
/// ordinal, until #173 owns identity merging.
/// </summary>
internal static class StageOneProjection
{
    private static readonly HashSet<string> SystemLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Interface", "Blue Box", "Notification", "Quest",
        "Alert", "Warning", "Status", "Level Up", "Message",
    };

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> NoPronouns =
        new Dictionary<string, IReadOnlyDictionary<string, int>>();

    private static readonly IReadOnlyDictionary<string, CastingPreference> NoOverrides =
        new Dictionary<string, CastingPreference>();

    public static StageOneProjectionResult Project(
        IReadOnlyList<ChapterBlock> blocks,
        IReadOnlyDictionary<int, StageOneResult> responses,
        IReadOnlyList<FailedAnalysisBlock>? failedBlocks = null)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(responses);

        List<StageOneOccurrence> occurrences = [];
        List<SourceSpan> unknownSpans = [];
        foreach (ChapterBlock block in blocks)
        {
            responses.TryGetValue(block.BlockIndex, out StageOneResult? response);
            Dictionary<string, StageOneSpeaker> declared = [];
            List<StageOneSpeaker> declaredSpeakers = [];
            if (response is not null)
            {
                HashSet<string> declaredIds = new(StringComparer.Ordinal);
                foreach (StageOneSpeaker speaker in response.Speakers)
                {
                    if (declaredIds.Add(speaker.Id))
                    {
                        declared.Add(speaker.Id, speaker);
                        declaredSpeakers.Add(speaker);
                    }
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
                var occurrence = new StageOneOccurrence(
                    block.BlockIndex,
                    block.SpineIndex,
                    speaker.Id,
                    speaker.Name,
                    speaker.Aliases,
                    CleanAliases(speaker, declaredSpeakers),
                    speaker.Gender,
                    speaker.Viewpoint,
                    sentences.Select(entry => block.SentenceStartIndex + entry.Offset).ToArray(),
                    sentences.Select(entry => entry.Sentence.Text).ToArray(),
                    sentences.Select(entry => entry.Sentence.Span).ToArray());
                if (IsSystemLabel(occurrence.Name)
                    || IsProperOrProtagonist(occurrence.Name)
                    || occurrence.SentenceIndices.Count >= 2)
                {
                    blockOccurrences.Add(occurrence);
                }
                else
                {
                    unknownSpans.AddRange(occurrence.Spans);
                }
            }

            blockOccurrences.Sort(
                (left, right) => left.SentenceIndices[0].CompareTo(right.SentenceIndices[0]));
            occurrences.AddRange(blockOccurrences);
        }

        unknownSpans.Sort((left, right) =>
        {
            int spine = left.SpineIndex.CompareTo(right.SpineIndex);
            return spine != 0 ? spine : left.CharStart.CompareTo(right.CharStart);
        });

        List<StageOneOccurrence> systemOccurrences = [];
        List<StageOneOccurrence> namedOccurrences = [];
        foreach (StageOneOccurrence occurrence in occurrences)
        {
            (IsSystemLabel(occurrence.Name) ? systemOccurrences : namedOccurrences).Add(occurrence);
        }

        List<CharacterReview> rows = new(occurrences.Count);
        if (systemOccurrences.Count > 0)
        {
            rows.Add(new CharacterReview(
                "System",
                "System",
                systemOccurrences.Sum(occurrence => occurrence.SentenceIndices.Count),
                MergeCleanedAliases(systemOccurrences),
                systemOccurrences.SelectMany(occurrence => occurrence.Texts).Take(3).ToArray(),
                systemOccurrences.SelectMany(occurrence => occurrence.Spans).ToArray(),
                ["System"],
                NoPronouns,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["System"] = "female" },
                NoOverrides));
        }

        List<StageOneOccurrence> proper = [.. namedOccurrences.Where(occurrence => IsProperOrProtagonist(occurrence.Name))];
        Dictionary<string, int> nameCounts = new(StringComparer.Ordinal);
        Dictionary<(string Name, int BlockIndex), int> blockCounts = [];
        foreach (StageOneOccurrence occurrence in proper)
        {
            nameCounts[occurrence.Name] = nameCounts.GetValueOrDefault(occurrence.Name) + 1;
            (string, int) blockKey = (occurrence.Name, occurrence.BlockIndex);
            blockCounts[blockKey] = blockCounts.GetValueOrDefault(blockKey) + 1;
        }

        Dictionary<(string Name, int SpineIndex), int> chapterCounts = [];
        foreach (StageOneOccurrence occurrence in namedOccurrences)
        {
            if (IsProperOrProtagonist(occurrence.Name))
            {
                continue;
            }

            (string, int) chapterKey = (occurrence.Name, occurrence.SpineIndex);
            chapterCounts[chapterKey] = chapterCounts.GetValueOrDefault(chapterKey) + 1;
        }

        Dictionary<(string Name, int BlockIndex), int> ordinals = [];
        Dictionary<(string Name, int SpineIndex), int> chapterOrdinals = [];
        foreach (StageOneOccurrence occurrence in namedOccurrences)
        {
            string characterId;
            if (IsProperOrProtagonist(occurrence.Name))
            {
                characterId = occurrence.Name;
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
            }
            else
            {
                characterId = occurrence.Name + " (ch. " + (occurrence.SpineIndex + 1) + ")";
                (string, int) chapterKey = (occurrence.Name, occurrence.SpineIndex);
                if (chapterCounts[chapterKey] > 1)
                {
                    int ordinal = chapterOrdinals.GetValueOrDefault(chapterKey) + 1;
                    chapterOrdinals[chapterKey] = ordinal;
                    characterId += " #" + ordinal;
                }
            }

            rows.Add(new CharacterReview(
                characterId,
                characterId,
                occurrence.SentenceIndices.Count,
                occurrence.CleanedAliases,
                occurrence.Texts.Take(3).ToArray(),
                occurrence.Spans,
                [characterId],
                NoPronouns,
                new Dictionary<string, string>(StringComparer.Ordinal) { [characterId] = occurrence.Gender },
                NoOverrides));
        }

        if (rows.Count == 0)
        {
            int firstBlock = blocks.Count > 0 ? blocks[0].BlockIndex : 0;
            throw new AnalysisFailedException(
                "Online analysis attributed no keyed sentence to any declared speaker starting at 'stage1/block-"
                    + firstBlock
                    + "'.",
                AnalysisFailureKind.WorkerReported);
        }

        return new StageOneProjectionResult(
            AnalysisResult.FromRows(rows, unknownSpans, failedBlocks: failedBlocks), occurrences);
    }

    /// <summary>
    /// True when the name has one token that is not an article or blocklisted and either carries
    /// an uppercase letter or is written in a caseless script. The first-person "U" code is never
    /// a name.
    /// </summary>
    internal static bool IsProperName(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "U", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string rawToken in trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = TrimPunctuation(rawToken);
            if (token.Length == 0 || IsArticle(token) || NameBlocklist.IsBlocked(token))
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

    private static bool IsProperOrProtagonist(string name) =>
        IsProtagonist(name) || IsProperName(name);

    internal static bool IsProtagonist(string name) =>
        string.Equals(name.Trim(), "Protagonist", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSystemLabel(string name) => SystemLabels.Contains(NormalizeSystemLabel(name));

    private static string NormalizeSystemLabel(string name)
    {
        string label = name.Trim();
        while (label.Length > 0 && IsBracket(label[0]))
        {
            label = label[1..].TrimStart();
        }

        while (label.Length > 0 && IsBracket(label[^1]))
        {
            label = label[..^1].TrimEnd();
        }

        int colon = label.IndexOf(':');
        if (colon >= 0)
        {
            label = label[..colon].Trim();
        }

        return label.TrimEnd('.', '!', '?', ',', ';', ':');
    }

    private static bool IsBracket(char character) =>
        character is '[' or ']' or '(' or ')' or '{' or '}' or '<' or '>';

    private static bool IsArticle(string token) =>
        token.Equals("the", StringComparison.OrdinalIgnoreCase)
        || token.Equals("a", StringComparison.OrdinalIgnoreCase)
        || token.Equals("an", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Cleans one speaker's raw aliases against every speaker declared in the same block. An alias
    /// that names another speaker, carries a possessive, leads with "the ", or consists only of
    /// titles, roles, pronouns, or generics cannot identify the speaker on its own. The first four
    /// distinct aliases survive.
    /// </summary>
    internal static List<string> CleanAliases(
        StageOneSpeaker speaker,
        IReadOnlyList<StageOneSpeaker> declared)
    {
        List<string> kept = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string rawAlias in speaker.Aliases)
        {
            if (kept.Count == 4)
            {
                break;
            }

            string alias = rawAlias.Trim();
            if (alias.Length == 0
                || string.Equals(alias, speaker.Name.Trim(), StringComparison.OrdinalIgnoreCase)
                || alias.StartsWith("the ", StringComparison.OrdinalIgnoreCase)
                || HasPossessive(alias))
            {
                continue;
            }

            List<string> tokens = Tokenize(alias);
            int first = 0;
            while (first < tokens.Count && IsArticle(tokens[first]))
            {
                first++;
            }

            if (first == tokens.Count || ContainsDeclaredName(tokens, speaker.Id, declared))
            {
                continue;
            }

            bool onlyWeakTokens = true;
            for (int index = first; index < tokens.Count; index++)
            {
                string token = tokens[index];
                if (!NameBlocklist.IsBlocked(token)
                    && !NameBlocklist.IsTitleStop(token)
                    && !NameBlocklist.IsRoleLabel(token))
                {
                    onlyWeakTokens = false;
                    break;
                }
            }

            if (onlyWeakTokens)
            {
                continue;
            }

            if (seen.Add(alias))
            {
                kept.Add(alias);
            }
        }

        return kept;
    }

    private static bool ContainsDeclaredName(
        List<string> aliasTokens,
        string speakerId,
        IReadOnlyList<StageOneSpeaker> declared)
    {
        foreach (StageOneSpeaker other in declared)
        {
            if (string.Equals(other.Id, speakerId, StringComparison.Ordinal))
            {
                continue;
            }

            string name = other.Name.Trim();
            List<string> nameTokens = Tokenize(name);
            if (name.Length < 3 || nameTokens.Count == 0)
            {
                continue;
            }

            for (int start = 0; start + nameTokens.Count <= aliasTokens.Count; start++)
            {
                bool matches = true;
                for (int index = 0; index < nameTokens.Count; index++)
                {
                    if (!string.Equals(
                        aliasTokens[start + index],
                        nameTokens[index],
                        StringComparison.OrdinalIgnoreCase))
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasPossessive(string alias)
    {
        for (int index = 0; index + 1 < alias.Length; index++)
        {
            if (alias[index] != '\'' && alias[index] != '\u2019')
            {
                continue;
            }

            if (alias[index + 1] == 's'
                && (index + 2 == alias.Length || !IsWordCharacter(alias[index + 2])))
            {
                return true;
            }
        }

        return alias.Length >= 2
            && (alias[^1] == '\'' || alias[^1] == '\u2019')
            && alias[^2] == 's';
    }

    private static bool IsWordCharacter(char character) =>
        char.IsLetterOrDigit(character) || character == '_';

    private static List<string> Tokenize(string value)
    {
        List<string> tokens = [];
        int start = -1;
        for (int index = 0; index <= value.Length; index++)
        {
            bool word = index < value.Length && char.IsLetterOrDigit(value[index]);
            if (word && start < 0)
            {
                start = index;
            }
            else if (!word && start >= 0)
            {
                tokens.Add(value[start..index]);
                start = -1;
            }
        }

        return tokens;
    }

    private static List<string> MergeCleanedAliases(IEnumerable<StageOneOccurrence> occurrences)
    {
        List<string> merged = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (StageOneOccurrence occurrence in occurrences)
        {
            foreach (string alias in occurrence.CleanedAliases)
            {
                if (merged.Count == 4)
                {
                    return merged;
                }

                if (seen.Add(alias))
                {
                    merged.Add(alias);
                }
            }
        }

        return merged;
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
