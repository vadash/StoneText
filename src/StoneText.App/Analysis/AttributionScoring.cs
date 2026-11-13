namespace StoneText.App.Analysis;

/// <summary>
/// The committed chapter material one harness run scores: the hand-adjudicated speaker
/// table, the one-substring-per-quote keys, and the importer chapter text the offsets
/// below were verified against.
/// </summary>
public sealed record AttributionCaseInput(
    string AdjudicationMarkdown,
    string QuoteKeysText,
    string ChapterText);

/// <summary>
/// One attribution source for one harness run: the recorded result plus the per-fixture
/// alias map and the letter the run's biggest Unknown row resolves to.
/// </summary>
public sealed record AttributionRunInput(
    AnalysisResult Analysis,
    IReadOnlyDictionary<string, string> AliasCanon,
    string UnknownLetter);

/// <summary>
/// The deterministic quote-matching harness feeding the attribution scorer: parses the
/// committed hand adjudication and quote keys, maps each recorded result to
/// quote-indexed speaker letters, and scores the candidate map against the baseline map
/// through the untouched scorer. Pure over recorded evidence; live analysis stays out.
/// </summary>
public static class AttributionScoring
{
    /// <summary>
    /// Parses the committed adjudication table to index-to-letter truth.
    /// </summary>
    public static IReadOnlyDictionary<int, string> ParseTruth(string adjudicationMarkdown)
    {
        var truth = new Dictionary<int, string>();
        foreach (string line in adjudicationMarkdown.Split('\n'))
        {
            string[] cells = line.Trim().Split('|');
            if (cells.Length < 4
                || !int.TryParse(cells[1].Trim(), out int quote)
                || string.IsNullOrWhiteSpace(cells[2]))
            {
                continue;
            }

            truth[quote] = cells[2].Trim();
        }

        return truth;
    }

    /// <summary>
    /// Parses the committed quote-keys file to one key substring per quote index.
    /// </summary>
    public static IReadOnlyDictionary<int, string> ParseQuoteKeys(string quoteKeysText)
    {
        var keys = new Dictionary<int, string>();
        foreach (string line in quoteKeysText.Split('\n'))
        {
            string trimmed = line.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            int tab = trimmed.IndexOf('\t');
            if (tab <= 0 || !int.TryParse(trimmed[..tab], out int quote))
            {
                throw new InvalidOperationException($"Malformed quote-keys line: '{trimmed}'.");
            }

            keys[quote] = trimmed[(tab + 1)..];
        }

        return keys;
    }

    /// <summary>
    /// Finds each key substring in the chapter text; every key occurs exactly once.
    /// </summary>
    public static IReadOnlyDictionary<int, int> LocateQuotes(
        IReadOnlyDictionary<int, string> quoteKeys, string chapterText)
    {
        var offsets = new Dictionary<int, int>();
        foreach ((int quote, string key) in quoteKeys)
        {
            int first = chapterText.IndexOf(key, StringComparison.Ordinal);
            if (first < 0)
            {
                throw new InvalidOperationException($"Quote key {quote} occurs nowhere in the chapter text.");
            }

            if (chapterText.IndexOf(key, first + 1, StringComparison.Ordinal) >= 0)
            {
                throw new InvalidOperationException($"Quote key {quote} occurs more than once in the chapter text.");
            }

            offsets[quote] = first;
        }

        return offsets;
    }

    /// <summary>
    /// Derives one result's display-name canon: the committed alias map plus the result's
    /// own biggest Unknown row resolved to the run letter. Re-derived per result because
    /// row names are only known after the analysis runs.
    /// </summary>
    public static IReadOnlyDictionary<string, string> DeriveCanon(
        AnalysisResult analysis,
        IReadOnlyDictionary<string, string> aliasCanon,
        string unknownLetter)
    {
        var canon = new Dictionary<string, string>(aliasCanon, StringComparer.Ordinal);
        CharacterReview? biggestUnknown = analysis.Characters
            .Where(row => (row.DisplayName ?? "").StartsWith("Unknown", StringComparison.Ordinal))
            .OrderByDescending(row => row.Spans.Count)
            .FirstOrDefault();
        if (biggestUnknown is not null)
        {
            canon[biggestUnknown.DisplayName] = unknownLetter;
        }

        return canon;
    }

    /// <summary>
    /// Maps one result to quote-indexed speaker letters through the key occurrences: the
    /// overlapping span earliest in the chapter wins, unknown or missing spans stay
    /// unscored, and a display name outside the canon maps to no letter.
    /// </summary>
    public static IReadOnlyDictionary<int, string> MapSpeakers(
        AnalysisResult analysis,
        IReadOnlyDictionary<int, int> quoteOffsets,
        IReadOnlyDictionary<int, string> quoteKeys,
        IReadOnlyDictionary<string, string> canon)
    {
        var speakers = new Dictionary<int, string>();
        foreach ((int quote, int offset) in quoteOffsets)
        {
            int end = offset + quoteKeys[quote].Length;
            (int CharStart, int CharEnd, string CharacterId)? winner = null;
            foreach (CharacterReview row in analysis.Characters)
            {
                foreach (SourceSpan span in row.Spans)
                {
                    if (span.CharStart < end && offset < span.CharEnd
                        && (winner is null
                            || span.CharStart < winner.Value.CharStart
                            || (span.CharStart == winner.Value.CharStart && span.CharEnd < winner.Value.CharEnd)
                            || (span.CharStart == winner.Value.CharStart && span.CharEnd == winner.Value.CharEnd
                                && string.Compare(row.CharacterId, winner.Value.CharacterId, StringComparison.Ordinal) < 0)))
                    {
                        winner = (span.CharStart, span.CharEnd, row.CharacterId);
                    }
                }
            }

            if (winner is null)
            {
                continue;
            }

            string name = analysis.Characters.Single(row => row.CharacterId == winner.Value.CharacterId).DisplayName;
            if (canon.TryGetValue(name, out string? letter))
            {
                speakers[quote] = letter;
            }
        }

        return speakers;
    }

    /// <summary>
    /// End-to-end harness: builds truth, baseline, and candidate maps, then scores once.
    /// </summary>
    public static AttributionScore ScoreCase(
        AttributionCaseInput fixture,
        AttributionRunInput baseline,
        AttributionRunInput candidate)
    {
        IReadOnlyDictionary<int, string> truth = ParseTruth(fixture.AdjudicationMarkdown);
        IReadOnlyDictionary<int, string> keys = ParseQuoteKeys(fixture.QuoteKeysText);
        IReadOnlyDictionary<int, int> offsets = LocateQuotes(keys, fixture.ChapterText);
        IReadOnlyDictionary<int, string> baselineMap = MapSpeakers(
            baseline.Analysis, offsets, keys,
            DeriveCanon(baseline.Analysis, baseline.AliasCanon, baseline.UnknownLetter));
        IReadOnlyDictionary<int, string> candidateMap = MapSpeakers(
            candidate.Analysis, offsets, keys,
            DeriveCanon(candidate.Analysis, candidate.AliasCanon, candidate.UnknownLetter));
        return AttributionScorer.Score(truth, baselineMap, candidateMap);
    }
}
