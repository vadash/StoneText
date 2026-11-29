using System.Text;
using System.Text.Json;
using StoneText.App.Analysis.Online;
using StoneText.App.Conversion;

namespace StoneText.App.Workflow;

internal enum CarryOverSemanticDecision
{
    Match,
    NoMatch,
    Unresolved,
}

internal enum CarryOverSemanticConfidence
{
    High,
    Medium,
    Low,
}

internal sealed record CarryOverSemanticMatch(
    string CharacterId,
    string SourceCharacterId,
    CarryOverSemanticDecision Decision,
    CarryOverSemanticConfidence Confidence,
    string Evidence,
    string Reason);

internal sealed class CarryOverSemanticException(string message) : Exception(message);

/// <summary>Optional advisory matching over the shared OpenAI-compatible transport.</summary>
internal sealed class CarryOverSemanticRunner(OnlineWireClient client)
{
    internal static IReadOnlyList<CarryOverCandidate> Candidates(CarryOverReview review) =>
        review.Candidates.Where(candidate => candidate.SemanticEligible).ToArray();

    internal async Task<IReadOnlyList<CarryOverSemanticMatch>> MatchAsync(
        CarryOverReview review,
        CancellationToken cancellationToken)
    {
        CarryOverCandidate[] candidates = Candidates(review).ToArray();
        if (candidates.Length == 0)
            return [];
        var request = new
        {
            candidates = candidates.Select(candidate => new
            {
                character_id = candidate.CharacterId,
                source_character_id = candidate.SourceCharacterId,
                destination_name = candidate.DisplayName,
                destination_aliases = candidate.Aliases ?? [],
                destination_passages = candidate.PassageCount,
                destination_samples = candidate.Samples?.Take(3) ?? [],
                source_name = candidate.SourceDisplayName,
                source_aliases = candidate.SourceAliases ?? [],
                source_passages = candidate.SourcePassageCount,
                shared_passages = candidate.SharedPassages,
            }),
        };
        OnlinePromptMessage[] messages =
        [
            new("system", "Decide whether each proposed source and destination character is the same identity. Use names, distinctive aliases, passage counts, and the bounded destination samples. Generic titles and relationship aliases are not identity. Return one JSON object with a results array containing exactly one result per candidate. Each result needs character_id, source_character_id, decision (match, no_match, or unresolved), confidence (high, medium, or low), short evidence, and reason. A match must be one-to-one. Do not select or apply a voice."),
            new("user", Encoding.UTF8.GetString(ConversionJson.SerializeToUtf8(request))),
        ];
        string content = await client.ChatAsync(
            messages,
            "carry-over-semantic",
            temperature: 0,
            streaming: false,
            cancellationToken).ConfigureAwait(false);
        try
        {
            return Parse(content, candidates);
        }
        catch (Exception failure) when (failure is JsonException or InvalidOperationException or FormatException)
        {
            throw new CarryOverSemanticException("The semantic carry-over response was not a valid result object.");
        }
    }

    internal static IReadOnlyList<CarryOverSemanticMatch> Validate(
        CarryOverReview review,
        IReadOnlyList<CarryOverSemanticMatch> matches)
    {
        CarryOverCandidate[] candidates = Candidates(review).ToArray();
        if (matches.Count != candidates.Length)
            throw new CarryOverSemanticException("The semantic carry-over response did not contain one result per eligible candidate.");
        HashSet<(string CharacterId, string SourceCharacterId)> expected = candidates
            .Select(candidate => (candidate.CharacterId, candidate.SourceCharacterId))
            .ToHashSet();
        var seenCandidates = new HashSet<string>(StringComparer.Ordinal);
        var seenSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (CarryOverSemanticMatch match in matches)
        {
            if (!expected.Contains((match.CharacterId, match.SourceCharacterId))
                || !seenCandidates.Add(match.CharacterId)
                || !seenSources.Add(match.SourceCharacterId)
                || !ShortText(match.Evidence)
                || !ShortText(match.Reason))
            {
                throw new CarryOverSemanticException("The semantic carry-over response contained unknown, duplicate, or incomplete results.");
            }
        }
        return matches;
    }

    private static IReadOnlyList<CarryOverSemanticMatch> Parse(
        string content,
        IReadOnlyList<CarryOverCandidate> candidates)
    {
        using JsonDocument document = JsonDocument.Parse(content);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("results", out JsonElement results)
            || results.ValueKind != JsonValueKind.Array)
        {
            throw new CarryOverSemanticException("The semantic carry-over response had no results array.");
        }
        var parsed = new List<CarryOverSemanticMatch>(results.GetArrayLength());
        foreach (JsonElement result in results.EnumerateArray())
        {
            if (result.ValueKind != JsonValueKind.Object)
                throw new CarryOverSemanticException("The semantic carry-over response contained a non-object result.");
            string characterId = Required(result, "character_id");
            string sourceCharacterId = Required(result, "source_character_id");
            string decisionText = Required(result, "decision");
            string confidenceText = Required(result, "confidence");
            CarryOverSemanticDecision decision = decisionText switch
            {
                "match" => CarryOverSemanticDecision.Match,
                "no_match" => CarryOverSemanticDecision.NoMatch,
                "unresolved" => CarryOverSemanticDecision.Unresolved,
                _ => throw new CarryOverSemanticException("The semantic carry-over response contained an unknown decision."),
            };
            CarryOverSemanticConfidence confidence = confidenceText switch
            {
                "high" => CarryOverSemanticConfidence.High,
                "medium" => CarryOverSemanticConfidence.Medium,
                "low" => CarryOverSemanticConfidence.Low,
                _ => throw new CarryOverSemanticException("The semantic carry-over response contained an unknown confidence."),
            };
            parsed.Add(new CarryOverSemanticMatch(
                characterId,
                sourceCharacterId,
                decision,
                confidence,
                Required(result, "evidence"),
                Required(result, "reason")));
        }
        return Validate(new CarryOverReview("", candidates, 0), parsed);
    }

    private static string Required(JsonElement result, string property)
    {
        if (!result.TryGetProperty(property, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new CarryOverSemanticException($"The semantic carry-over response is missing {property}.");
        }
        return value.GetString()!;
    }

    private static bool ShortText(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 240;
}
