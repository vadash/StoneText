using StoneText.App.Analysis;

namespace StoneText.App.Workflow;

/// <summary>How strongly a previous cast row's name evidence supports a new character.</summary>
internal enum CarryOverBand
{
    None = 0,
    Alias = 1,
    Exact = 2,
}

/// <summary>One deterministic destination-to-source candidate selected from the name evidence.</summary>
internal sealed record CarryOverMatch(
    string CharacterId,
    CarriedCharacter Previous,
    CarryOverBand Band,
    bool Ambiguous,
    bool Contaminated = false,
    int SharedPassages = 0,
    int DestinationRank = 0,
    bool Eligible = false);

/// <summary>Matches analyzed characters to one exported cast without changing any assignment.</summary>
internal static class CarryOverMatching
{
    private const string PlaceholderPrefix = "unknown (";

    private static readonly HashSet<string> StaticNames = new(StringComparer.Ordinal)
    {
        "narrator",
        "fallback female",
        "fallback male",
        "unknown speaker",
    };

    private static readonly HashSet<string> GenericAliases = new(StringComparer.Ordinal)
    {
        "mr",
        "mrs",
        "ms",
        "miss",
        "dr",
        "sir",
        "lady",
        "lord",
        "king",
        "queen",
        "prince",
        "princess",
        "father",
        "mother",
        "dad",
        "mom",
        "son",
        "daughter",
        "brother",
        "sister",
        "uncle",
        "aunt",
        "husband",
        "wife",
        "captain",
        "general",
    };

    /// <summary>
    /// Folds a raw name surface to its matching key: case, surrounding punctuation and whitespace,
    /// a leading article, a possessive suffix, and a trailing chapter or occurrence suffix do not
    /// distinguish two spellings of one name. The suffix strip runs before edge trimming, because
    /// trimming would eat the suffix closing parenthesis first.
    /// </summary>
    internal static string NormalizeName(string value)
    {
        string folded = RemoveChapterSuffixes(value.ToLowerInvariant());
        folded = TrimEdges(folded);
        folded = RemoveLeadingArticle(folded);
        folded = RemovePossessive(folded);
        folded = TrimEdges(folded);
        return string.Join(' ', folded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string RemoveChapterSuffixes(string value)
    {
        string result = StripTrailingTag(value.TrimEnd(), IsHashTag);
        result = StripTrailingTag(result.TrimEnd(), IsChapterTag);
        return StripTrailingTag(result.TrimEnd(), IsHashTag);
    }

    private static string StripTrailingTag(string value, Func<string, bool> isTag)
    {
        if (!value.EndsWith(')'))
        {
            return value;
        }

        int open = value.LastIndexOf('(');
        if (open < 0)
        {
            return value;
        }

        string inner = value[(open + 1)..^1].Trim();
        return isTag(inner) ? value[..open].TrimEnd() : value;
    }

    private static bool IsHashTag(string inner) =>
        inner.Length > 1 && inner[0] == '#' && IsAllDigits(inner.AsSpan(1));

    private static bool IsChapterTag(string inner)
    {
        if (!inner.StartsWith("ch.", StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> rest = inner.AsSpan(3).TrimStart();
        int digits = 0;
        while (digits < rest.Length && char.IsAsciiDigit(rest[digits]))
        {
            digits++;
        }

        if (digits == 0)
        {
            return false;
        }

        if (digits == rest.Length)
        {
            return true;
        }

        return rest[digits] == '-' && IsAllDigits(rest[(digits + 1)..]);
    }

    private static bool IsAllDigits(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns at most one candidate per destination and source. Exact display-name evidence is
    /// allocated before distinctive alias evidence; conflicts stay visible as uncertain candidates.
    /// </summary>
    internal static IReadOnlyList<CarryOverMatch> Match(AnalysisResult analysis, CarryOverSource source)
    {
        DestinationRow[] destinations = RankDestinations(analysis.Characters);
        PreviousRow[] previousRows = RankPrevious(source.Characters);
        var edges = new List<Edge>();
        foreach (DestinationRow destination in destinations)
        {
            foreach (PreviousRow previous in previousRows)
            {
                CarryOverBand band = BandFor(destination.Names, previous.Names);
                if (band != CarryOverBand.None)
                    edges.Add(new Edge(destination, previous, band));
            }
        }

        var selected = new Dictionary<DestinationRow, Edge>();
        var usedSources = new HashSet<PreviousRow>();
        foreach (Edge edge in edges.OrderByDescending(edge => edge.Band)
                     .ThenBy(edge => edge.Destination.Rank)
                     .ThenBy(edge => edge.Previous.Rank)
                     .ThenBy(edge => edge.Previous.Character.DisplayName, StringComparer.Ordinal)
                     .ThenBy(edge => edge.Previous.Character.CharacterId, StringComparer.Ordinal))
        {
            if (selected.ContainsKey(edge.Destination) || !usedSources.Add(edge.Previous))
                continue;
            selected[edge.Destination] = edge;
        }

        var matches = new List<CarryOverMatch>(selected.Count);
        foreach (DestinationRow destination in destinations)
        {
            if (!selected.TryGetValue(destination, out Edge? chosen))
                continue;
            bool ambiguous = edges.Count(edge =>
                edge.Destination == destination || edge.Previous == chosen.Previous) > 1;
            bool contaminated = edges.Any(edge =>
                (edge.Destination == destination && edge.Previous != chosen.Previous)
                || (edge.Previous == chosen.Previous && edge.Destination != destination));
            int shared = Math.Min(destination.Character.PassageCount, chosen.Previous.Character.PassageCount);
            bool eligible = shared >= 50 || (shared >= 10 && destination.Rank <= 10);
            matches.Add(new CarryOverMatch(
                destination.Character.CharacterId,
                chosen.Previous.Character,
                chosen.Band,
                ambiguous,
                contaminated,
                shared,
                destination.Rank,
                eligible));
        }
        return matches;
    }
    internal static CarriedCharacter[] RankSource(IEnumerable<CarriedCharacter> characters) =>
        RankPrevious(characters).Select(row => row.Character).ToArray();

    internal static bool HasDestinationEvidence(AnalysisResult analysis, CarriedCharacter previous)
    {
        NameKeys previousNames = ReadNames(previous.DisplayName, previous.Aliases);
        return RankDestinations(analysis.Characters)
            .Any(destination => BandFor(destination.Names, previousNames) != CarryOverBand.None);
    }


    private static DestinationRow[] RankDestinations(IEnumerable<CharacterReview> characters) =>
        characters
            .Where(character => IsRankableName(character.DisplayName))
            .Select(character => new DestinationRow(character, ReadNames(character.DisplayName, character.Aliases)))
            .OrderByDescending(row => row.Character.PassageCount)
            .ThenBy(row => row.Character.DisplayName, StringComparer.Ordinal)
            .ThenBy(row => row.Character.CharacterId, StringComparer.Ordinal)
            .Select((row, index) => row with { Rank = index + 1 })
            .ToArray();

    private static PreviousRow[] RankPrevious(IEnumerable<CarriedCharacter> characters) =>
        characters
            .Where(character => IsRankableName(character.DisplayName))
            .Select(character => new PreviousRow(character, ReadNames(character.DisplayName, character.Aliases)))
            .OrderByDescending(row => row.Character.PassageCount)
            .ThenBy(row => row.Character.DisplayName, StringComparer.Ordinal)
            .ThenBy(row => row.Character.CharacterId, StringComparer.Ordinal)
            .Select((row, index) => row with { Rank = index + 1 })
            .ToArray();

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

    private static bool IsStaticName(string displayName) => StaticNames.Contains(NormalizeName(displayName));
    private static bool IsRankableName(string displayName)
    {
        string normalized = NormalizeName(displayName);
        return normalized.Length > 0 && !IsStaticName(displayName) && !IsPlaceholder(displayName);
    }

    private static NameKeys ReadNames(string displayName, IReadOnlyList<string> aliases)
    {
        string display = NormalizeName(displayName);
        if (display.Length == 0 || GenericAliases.Contains(display))
            display = "";
        var distinctiveAliases = new HashSet<string>(StringComparer.Ordinal);
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (display.Length > 0 && seen.Add(display))
            keys.Add(display);
        foreach (string alias in aliases)
        {
            string key = NormalizeName(alias);
            if (key.Length == 0 || GenericAliases.Contains(key))
                continue;
            distinctiveAliases.Add(key);
            if (seen.Add(key))
                keys.Add(key);
        }
        return new NameKeys(display, distinctiveAliases.ToArray(), keys.ToArray());
    }

    private static CarryOverBand BandFor(NameKeys current, NameKeys previous)
    {
        if (current.DisplayName.Length > 0 && current.DisplayName == previous.DisplayName)
            return CarryOverBand.Exact;
        if (current.Aliases.Any(previous.Keys.Contains)
            || previous.Aliases.Any(current.Keys.Contains))
        {
            return CarryOverBand.Alias;
        }
        return CarryOverBand.None;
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

    private sealed record NameKeys(string DisplayName, string[] Aliases, string[] Keys);

    private sealed record DestinationRow(CharacterReview Character, NameKeys Names)
    {
        internal int Rank { get; init; }
    }

    private sealed record PreviousRow(CarriedCharacter Character, NameKeys Names)
    {
        internal int Rank { get; init; }
    }

    private sealed record Edge(DestinationRow Destination, PreviousRow Previous, CarryOverBand Band);
}
