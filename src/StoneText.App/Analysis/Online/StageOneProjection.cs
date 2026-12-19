using StoneText.App.Analysis;
using StoneText.App.Conversion;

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
    IReadOnlyList<SourceSpan> Spans,
    bool Proper = true,
    string Age = "unknown");

/// <summary>The retained local occurrences, the spans no retained speaker owns, and the keyed
/// sentences the model coded as narrator rather than speaker text.</summary>
internal sealed record StageOneLocalResult(
    IReadOnlyList<StageOneOccurrence> Occurrences,
    IReadOnlyList<SourceSpan> UnknownSpans,
    int NarratorSentences);

/// <summary>
/// Builds the local speaker occurrences from the parsed Stage 1 replies. A keyed sentence coded
/// "N" is dropped as narrator text, and every other keyed sentence no retained speaker owns goes
/// to unknown spans. A system label folds globally into one
/// fixed row with unknown gender and age, the protagonist always becomes a row, and every other speaker becomes a row
/// only when both Stage 1 and the closed-class name check agree it is proper, or when it has at
/// least two assigned passages in its block. The local occurrences feed deterministic exact-name
/// folding, optional grounded linking, and the final review projection, where a recurring bare
/// role gets a chapter suffix and a same-section collision adds an occurrence suffix.
/// </summary>
internal static class StageOneProjection
{
    private static readonly HashSet<string> SystemLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Interface", "Blue Box", "Notification", "Quest",
        "Alert", "Warning", "Status", "Level Up", "Message",
    };

    /// <summary>The closed vocabulary of a system notice; a multi-word label built only
    /// from these words ("SYSTEM MESSAGE", "System Alert Notification") is a system label.</summary>
    private static readonly HashSet<string> SystemWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Interface", "Notification", "Quest", "Alert", "Warning", "Status",
        "Message", "Blue", "Box", "Level", "Up",
    };

    internal static StageOneLocalResult Build(
        IReadOnlyList<ChapterBlock> blocks,
        IReadOnlyDictionary<int, StageOneResult> responses)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(responses);

        List<StageOneOccurrence> occurrences = [];
        List<SourceSpan> unknownSpans = [];
        int narratorSentences = 0;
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
                    || !response.Assignments.TryGetValue(sentence.Key, out string? rawCode))
                {
                    unknownSpans.AddRange(SpeakableSpans(sentence));
                    continue;
                }

                string code = rawCode.Trim();
                if (IsNarratorCode(code))
                {
                    narratorSentences++;
                    continue;
                }

                if (string.Equals(code, "U", StringComparison.OrdinalIgnoreCase)
                    || !declared.TryGetValue(code, out StageOneSpeaker? speaker))
                {
                    unknownSpans.AddRange(SpeakableSpans(sentence));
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
                    sentences.SelectMany(entry => SpeakableSpans(entry.Sentence)).ToArray(),
                    speaker.Proper ?? true,
                    speaker.Age);
                // The C# floor: a speaker is bare whenever Stage 1 says proper:false or the
                // closed-class name check says false. Bare occurrences need two passages.
                if (IsSystemLabel(occurrence.Name)
                    || IsProtagonist(occurrence.Name)
                    || (occurrence.Proper && IsProperName(occurrence.Name))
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

        return new StageOneLocalResult(occurrences, unknownSpans, narratorSentences);
    }

    private static IEnumerable<SourceSpan> SpeakableSpans(KeyedSentence sentence)
    {
        foreach (SourceSpan span in sentence.UtteranceSpans)
        {
            int start = Math.Clamp(span.CharStart - sentence.Span.CharStart, 0, sentence.Text.Length);
            int end = Math.Clamp(span.CharEnd - sentence.Span.CharStart, start, sentence.Text.Length);
            if (end > start && SynthesisChunkPlanner.IsSpeakable(sentence.Text[start..end]))
                yield return span;
        }
    }

    /// <summary>
    /// True for the reserved narrator code "N". N marks a keyed sentence whose quoted or written
    /// text is not an utterance, so it never names a speaker and never becomes an unknown span.
    /// </summary>
    internal static bool IsNarratorCode(string? code) =>
        string.Equals(code, "N", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the name has one token that is not an article, blocklisted term, title, or role
    /// and either carries an uppercase letter or is written in a caseless script. The first-person
    /// "U" code is never a name.
    /// </summary>
    internal static bool IsProperName(string name)
    {
        string trimmed = StripTrailingIdSuffix(name.Trim());
        if (trimmed.Length == 0 || string.Equals(trimmed, "U", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string rawToken in trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = TrimPunctuation(rawToken);
            if (token.Length == 0
                || IsArticle(token)
                || NameBlocklist.IsBlocked(token)
                || NameBlocklist.IsTitleStop(token)
                || NameBlocklist.IsRoleLabel(token))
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

    /// <summary>
    /// Drops a provider's trailing "_&lt;digits&gt;" disambiguator before identity comparison or
    /// role classification, so "Guard_1" is still a bare role and "Mara_2" still compares as Mara.
    /// </summary>
    internal static string StripTrailingIdSuffix(string value)
    {
        int digitStart = value.Length;
        while (digitStart > 0 && char.IsDigit(value[digitStart - 1]))
        {
            digitStart--;
        }

        return digitStart < value.Length && digitStart > 0 && value[digitStart - 1] == '_'
            ? value[..(digitStart - 1)]
            : value;
    }

    internal static bool IsProtagonist(string name) =>
        string.Equals(name.Trim(), "Protagonist", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSystemLabel(string name)
    {
        string label = NormalizeSystemLabel(name);
        if (SystemLabels.Contains(label))
        {
            return true;
        }

        // Providers also emit multi-word notices ("SYSTEM MESSAGE", "System Alert") that
        // the exact set misses. Every word of such a label is a system word, while a
        // personal name always carries at least one word outside that closed set.
        string[] words = label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
        {
            return false;
        }

        foreach (string word in words)
        {
            if (!SystemWords.Contains(word))
            {
                return false;
            }
        }

        return true;
    }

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

    internal static bool IsArticle(string token) =>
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

            foreach (string nameToken in nameTokens)
            {
                if (nameToken.Length < 3
                    || IsArticle(nameToken)
                    || NameBlocklist.IsBlocked(nameToken)
                    || NameBlocklist.IsTitleStop(nameToken)
                    || NameBlocklist.IsRoleLabel(nameToken))
                {
                    continue;
                }

                foreach (string aliasToken in aliasTokens)
                {
                    if (string.Equals(aliasToken, nameToken, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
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

            if (alias[index + 1] is 's' or 'S'
                && (index + 2 == alias.Length || !IsWordCharacter(alias[index + 2])))
            {
                return true;
            }
        }

        return alias.Length >= 2
            && (alias[^1] == '\'' || alias[^1] == '\u2019')
            && alias[^2] is 's' or 'S';
    }

    private static bool IsWordCharacter(char character) =>
        char.IsLetterOrDigit(character) || character == '_';

    internal static List<string> Tokenize(string value)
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
