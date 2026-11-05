using StoneText.App.Analysis;

namespace StoneText.App.Workflow;

/// <summary>
/// How strongly a previous cast row's name evidence supports a new character. The values are
/// ordered so a stronger band compares greater than a weaker one.
/// </summary>
internal enum CarryOverBand
{
    None = 0,
    Partial = 1,
    Alias = 2,
    Exact = 3,
}

/// <summary>
/// One new character matched to its best previous cast row, with the strongest band found and
/// whether more than one candidate existed on either side.
/// </summary>
internal sealed record CarryOverMatch(
    string CharacterId,
    CarriedCharacter Previous,
    CarryOverBand Band,
    bool Ambiguous);

/// <summary>
/// Matches an analyzed book's characters to an exported cast by name evidence alone. The match is
/// a proposal: it never edits a cast row, and a previous row may seed several new rows because the
/// live book re-clusters passage identity independently.
/// </summary>
internal static class CarryOverMatching
{
    private const string ManualProvenance = "manual";
    private const string PlaceholderPrefix = "unknown (";

    /// <summary>
    /// Folds a raw name surface to its matching key: case, surrounding punctuation and whitespace,
    /// a leading article, and a possessive suffix do not distinguish two spellings of one name.
    /// An empty result carries no identity and callers drop it from the key set.
    /// </summary>
    internal static string NormalizeName(string value)
    {
        string folded = TrimEdges(value.ToLowerInvariant());
        folded = RemoveLeadingArticle(folded);
        folded = RemovePossessive(folded);
        folded = TrimEdges(folded);
        return string.Join(' ', folded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// One entry per new character that has at least one previous candidate, in the analysis
    /// order. Each entry names the strongest candidate for that character; an unmatched character
    /// is omitted and a previous row may appear in several entries.
    /// </summary>
    internal static IReadOnlyList<CarryOverMatch> Match(AnalysisResult analysis, CarryOverSource source)
    {
        HashSet<string> manualIds = ManualAssignmentIds(source.Assignments);

        var previousRows = new List<PreviousRow>(source.Characters.Count);
        foreach (CarriedCharacter character in source.Characters)
        {
            if (IsPlaceholder(character.DisplayName))
                continue;
            previousRows.Add(new PreviousRow(
                character,
                ReadNames(character.DisplayName, character.Aliases),
                manualIds.Contains(character.CharacterId)));
        }

        var pending = new List<PendingMatch>(analysis.Characters.Count);
        var candidatesByPrevious = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (CharacterReview character in analysis.Characters)
        {
            if (IsPlaceholder(character.DisplayName))
                continue;

            NameKeys names = ReadNames(character.DisplayName, character.Aliases);
            PreviousRow? best = null;
            CarryOverBand bestBand = CarryOverBand.None;
            int candidates = 0;
            foreach (PreviousRow previous in previousRows)
            {
                CarryOverBand band = BandFor(names, previous.Names);
                if (band == CarryOverBand.None)
                    continue;

                candidates++;
                candidatesByPrevious[previous.Character.CharacterId] =
                    candidatesByPrevious.GetValueOrDefault(previous.Character.CharacterId) + 1;
                if (best is null || CompareCandidates(previous, best) < 0)
                {
                    best = previous;
                    bestBand = band;
                }
            }

            if (best is not null)
                pending.Add(new PendingMatch(character.CharacterId, best, bestBand, candidates));
        }

        var matches = new List<CarryOverMatch>(pending.Count);
        foreach (PendingMatch match in pending)
        {
            bool ambiguous = match.CandidateCount > 1
                || candidatesByPrevious.GetValueOrDefault(match.Previous.Character.CharacterId) > 1;
            matches.Add(new CarryOverMatch(
                match.CharacterId,
                match.Previous.Character,
                match.Band,
                ambiguous));
        }
        return matches;
    }

    private static bool IsPlaceholder(string displayName)
    {
        string trimmed = displayName.Trim();
        if (trimmed.Length <= PlaceholderPrefix.Length
            || !trimmed.StartsWith(PlaceholderPrefix, StringComparison.OrdinalIgnoreCase)
            || trimmed[^1] != ')')
        {
            return false;
        }

        ReadOnlySpan<char> id = trimmed.AsSpan(PlaceholderPrefix.Length, trimmed.Length - PlaceholderPrefix.Length - 1);
        if (id.IsEmpty)
            return false;
        foreach (char character in id)
        {
            if (!char.IsAsciiDigit(character))
                return false;
        }
        return true;
    }

    private static HashSet<string> ManualAssignmentIds(IReadOnlyList<CarriedAssignment> assignments)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (CarriedAssignment assignment in assignments)
        {
            if (!string.Equals(assignment.Provenance, ManualProvenance, StringComparison.OrdinalIgnoreCase))
                continue;
            ids.Add(assignment.Role);
            if (assignment.CharacterId is not null)
                ids.Add(assignment.CharacterId);
        }
        return ids;
    }

    private static NameKeys ReadNames(string displayName, IReadOnlyList<string> aliases)
    {
        string display = NormalizeName(displayName);
        var aliasesSet = new HashSet<string>(StringComparer.Ordinal);
        var keys = new List<NameKey>(aliases.Count + 1);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (display.Length > 0 && seen.Add(display))
            keys.Add(NewKey(display));
        foreach (string alias in aliases)
        {
            string key = NormalizeName(alias);
            if (key.Length == 0)
                continue;
            aliasesSet.Add(key);
            if (seen.Add(key))
                keys.Add(NewKey(key));
        }
        return new NameKeys(display, keys.ToArray(), aliasesSet);
    }

    private static NameKey NewKey(string text) => new(text, text.Split(' '));

    private static CarryOverBand BandFor(NameKeys current, NameKeys previous)
    {
        if (IsExact(current, previous))
            return CarryOverBand.Exact;
        if (SharesKey(current, previous))
            return CarryOverBand.Alias;
        if (HasPartialKey(current.Keys, previous.Keys))
            return CarryOverBand.Partial;
        return CarryOverBand.None;
    }

    private static bool IsExact(NameKeys current, NameKeys previous) =>
        (current.DisplayName.Length > 0 && current.DisplayName == previous.DisplayName)
        || (current.DisplayName.Length > 0 && previous.Aliases.Contains(current.DisplayName))
        || (previous.DisplayName.Length > 0 && current.Aliases.Contains(previous.DisplayName));

    private static bool SharesKey(NameKeys current, NameKeys previous)
    {
        foreach (NameKey left in current.Keys)
        {
            foreach (NameKey right in previous.Keys)
            {
                if (left.Text == right.Text)
                    return true;
            }
        }
        return false;
    }

    private static bool HasPartialKey(NameKey[] left, NameKey[] right)
    {
        foreach (NameKey candidate in left)
        {
            foreach (NameKey other in right)
            {
                if (ContainsTokens(candidate, other) || ContainsTokens(other, candidate))
                    return true;
            }
        }
        return false;
    }

    private static bool ContainsTokens(NameKey inner, NameKey outer)
    {
        if (inner.Tokens.Length > outer.Tokens.Length)
            return false;
        for (int start = 0; start + inner.Tokens.Length <= outer.Tokens.Length; start++)
        {
            int offset = 0;
            while (offset < inner.Tokens.Length && inner.Tokens[offset] == outer.Tokens[start + offset])
                offset++;
            if (offset == inner.Tokens.Length)
                return true;
        }
        return false;
    }

    private static int CompareCandidates(PreviousRow left, PreviousRow right)
    {
        if (left.Manual != right.Manual)
            return left.Manual ? -1 : 1;

        int byPassages = right.Character.PassageCount.CompareTo(left.Character.PassageCount);
        if (byPassages != 0)
            return byPassages;

        return CompareIdentities(left.Character.CharacterId, right.Character.CharacterId);
    }

    private static int CompareIdentities(string left, string right)
    {
        bool leftNumeric = long.TryParse(left, out long leftValue);
        bool rightNumeric = long.TryParse(right, out long rightValue);
        if (leftNumeric != rightNumeric)
            return leftNumeric ? -1 : 1;
        if (leftNumeric)
        {
            int byValue = leftValue.CompareTo(rightValue);
            if (byValue != 0)
                return byValue;
        }
        return string.CompareOrdinal(left, right);
    }

    private static string TrimEdges(string value)
    {
        int start = 0;
        int end = value.Length;
        while (start < end && IsEdge(value[start]))
            start++;
        while (end > start && IsEdge(value[end - 1]))
            end--;
        return value[start..end];
    }

    private static bool IsEdge(char character) => char.IsPunctuation(character) || char.IsWhiteSpace(character);

    private static string RemoveLeadingArticle(string value)
    {
        if (value.StartsWith("the ", StringComparison.Ordinal))
            return value[4..];
        if (value.StartsWith("an ", StringComparison.Ordinal))
            return value[3..];
        if (value.StartsWith("a ", StringComparison.Ordinal))
            return value[2..];
        return value;
    }

    private static string RemovePossessive(string value)
    {
        if (value.Length >= 2 && value[^1] == 's' && value[^2] is '\'' or '’')
            return value[..^2];
        return value;
    }

    private readonly record struct NameKey(string Text, string[] Tokens);

    private sealed record NameKeys(string DisplayName, NameKey[] Keys, HashSet<string> Aliases);

    private sealed record PreviousRow(CarriedCharacter Character, NameKeys Names, bool Manual);

    private readonly record struct PendingMatch(
        string CharacterId,
        PreviousRow Previous,
        CarryOverBand Band,
        int CandidateCount);
}
