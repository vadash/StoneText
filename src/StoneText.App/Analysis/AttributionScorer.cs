namespace StoneText.App.Analysis;

/// <summary>
/// The verdict over quote-indexed speaker maps from one training chapter or control
/// chapter: how many baseline errors the candidate fixes, how many correct baseline
/// attributions it regresses, both rates per 100 baseline errors, and whether the
/// regression count stays within one third of the fixed count.
/// </summary>
public sealed record AttributionScore(
    int Fixed,
    int Regressed,
    int BaselineErrors,
    double FixedPer100,
    double RegressedPer100,
    double Net,
    bool PassesCap);

/// <summary>
/// Scores one attribution source against the hand-adjudicated truth with the baseline
/// as the error denominator. Speaker ids compare with ordinal equality; a missing or
/// empty map entry is not a speaker and never matches.
/// </summary>
public static class AttributionScorer
{
    /// <summary>
    /// Scores the candidate map quote by quote. A quote is fixed when the baseline is
    /// wrong and the candidate matches truth, and regressed when the baseline matches
    /// truth and the candidate does not. A quote with no known candidate is neither,
    /// even when the baseline is wrong.
    /// </summary>
    public static AttributionScore Score(
        IReadOnlyDictionary<int, string> truth,
        IReadOnlyDictionary<int, string> baseline,
        IReadOnlyDictionary<int, string> candidate)
    {
        int fixedCount = 0;
        int regressedCount = 0;
        int errors = 0;
        foreach ((int quote, string expected) in truth)
        {
            bool baselineKnown = baseline.TryGetValue(quote, out string? baselineSpeaker)
                && !string.IsNullOrEmpty(baselineSpeaker);
            bool baselineWrong = !baselineKnown
                || !string.Equals(baselineSpeaker, expected, StringComparison.Ordinal);
            if (baselineWrong)
            {
                errors++;
            }

            if (!candidate.TryGetValue(quote, out string? candidateSpeaker)
                || string.IsNullOrEmpty(candidateSpeaker))
            {
                continue;
            }

            bool candidateRight = string.Equals(candidateSpeaker, expected, StringComparison.Ordinal);
            if (baselineWrong && candidateRight)
            {
                fixedCount++;
            }
            else if (!baselineWrong && !candidateRight)
            {
                regressedCount++;
            }
        }

        double fixedPer100 = errors == 0 ? 0.0 : 100.0 * fixedCount / errors;
        double regressedPer100 = errors == 0 ? 0.0 : 100.0 * regressedCount / errors;
        bool passesCap = errors == 0 ? regressedCount == 0 : regressedCount * 3 <= fixedCount;
        return new AttributionScore(
            fixedCount,
            regressedCount,
            errors,
            fixedPer100,
            regressedPer100,
            fixedPer100 - regressedPer100,
            passesCap);
    }
}
