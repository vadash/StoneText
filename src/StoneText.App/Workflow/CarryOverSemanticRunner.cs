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
    string Evidence);

internal sealed class CarryOverSemanticException(string message) : Exception(message);

/// <summary>Optional advisory matching over the shared OpenAI-compatible transport.</summary>
internal sealed class CarryOverSemanticRunner(OnlineWireClient client)
{
    private const string SystemPrompt = """
<role>
goal: decide whether each proposed source and destination character pair in <data> is the **same identity**, returning one strict JSON "results" array.

method:
* compare names, **distinctive aliases**, passage counts, and sample quotes.
* generic titles and relationship aliases -> mark "no_match" or "unresolved".
* verify every character_id and source_character_id maps **one-to-one**.
</role>
""";

    private const string UserConstraints = """
<rules>
* when names, **distinctive aliases**, and sample context align, set decision to "match" with supporting **evidence**.
* when a pair shares only **generic titles** or relationship aliases, set decision to "no_match" or "unresolved".
* when evidence is insufficient or **ambiguous**, set decision to "unresolved" and confidence to "low" or "medium".
* **one-to-one**: duplicate or altered IDs -> emit each character_id and source_character_id **once** using exact IDs from <data>.
* **completeness**: omitting or adding pairs -> emit **exact count** of one result per candidate in <data>.
* **evidence**: empty or overlong text -> write one short non-empty justification under 240 characters.
* voice selection or application -> omit, output **identity judgments** only.
</rules>

<schema>
{
  "results": [
    {
      "character_id": "exact character_id from <data>",
      "source_character_id": "exact source_character_id from <data>",
      "decision": "match",
      "confidence": "high",
      "evidence": "short reason under 240 chars"
    }
  ]
}

* **decision**: strictly "match", "no_match", or "unresolved".
* **confidence**: strictly "high", "medium", or "low".
</schema>

goal: return **only** one valid JSON object matching <schema> now.
* non-JSON wrappers, markdown fences, or prose -> omit, output raw JSON only.
""";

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
                source_samples = candidate.SourceSamples?.Take(3) ?? [],
                shared_passages = candidate.SharedPassages,
            }),
        };
        string payload = Encoding.UTF8.GetString(ConversionJson.SerializeToUtf8(request));
        OnlinePromptMessage[] messages =
        [
            new("system", SystemPrompt),
            new("user", "<data>\n" + payload + "\n</data>\n\n" + UserConstraints),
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
                || !ShortText(match.Evidence))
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
                Required(result, "evidence")));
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
