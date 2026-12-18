using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// Parses one Stage 2 reply into the accepted high-confidence pair ids and the rejected remainder:
/// explicit non-match or low-confidence entries plus omitted expected pairs. A malformed root, a
/// missing result field, or an unknown or duplicate pair id is unusable, so the caller retries once
/// and otherwise resolves the whole batch as no_match.
/// </summary>
internal static class StageTwoResponse
{
    internal static (HashSet<string> Accepted, HashSet<string> Rejected) Parse(
        string json,
        IReadOnlyList<string> expectedPairIds)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(expectedPairIds);

        HashSet<string> expected = new(expectedPairIds, StringComparer.Ordinal);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("results", out JsonElement rawResults)
                || rawResults.ValueKind != JsonValueKind.Array)
            {
                throw Malformed("it is missing the results array");
            }

            HashSet<string> matched = new(StringComparer.Ordinal);
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (JsonElement entry in rawResults.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !TryString(entry, "pair_id", out string? pairId)
                    || !TryString(entry, "decision", out string? decision)
                    || !TryString(entry, "confidence", out string? confidence))
                {
                    throw Malformed(
                        "a result entry is missing a string pair_id, decision, or confidence");
                }

                if (!expected.Contains(pairId!) || !seen.Add(pairId!))
                {
                    throw Malformed("it names an unknown or duplicate pair id '" + pairId + "'");
                }

                if (string.Equals(decision, "match", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(confidence, "high", StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(pairId!);
                }
            }

            HashSet<string> rejected = new(expected, StringComparer.Ordinal);
            rejected.ExceptWith(matched);
            return (matched, rejected);
        }
        catch (JsonException exception)
        {
            throw Malformed(exception.Message);
        }
    }

    private static bool TryString(JsonElement element, string name, out string? value)
    {
        if (element.TryGetProperty(name, out JsonElement property)
            && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString();
            return value is not null;
        }

        value = null;
        return false;
    }

    private static FormatException Malformed(string detail) =>
        new("The Stage 2 reply is malformed: " + detail + ".");
}
