using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoneText.App.Analysis;

/// <summary>The reason an analysis failed; every failure is visible and never reads as success.</summary>
public enum AnalysisFailureKind
{
    AssetMissing,
    AssetCorrupt,
    SpawnFailed,
    JobAssignmentFailed,
    VersionMismatch,
    MalformedResponse,
    PrematureEof,
    WorkerExited,
    WorkerReported,
    Cancelled,
}

/// <summary>A visible analysis failure at the workflow seam; the message names the cause.</summary>
public sealed class AnalysisFailedException(string message, AnalysisFailureKind kind) : Exception(message)
{
    public AnalysisFailureKind Kind { get; } = kind;
}

public sealed record SourceSpan(int SpineIndex, string SourceHref, int CharStart, int CharEnd);

/// <summary>
/// One reviewed character: stable identity, dialogue-passage count, aliases, samples, spans,
/// and every original identity retained across manual merges (an unmerged row lists only its own).
/// </summary>
public sealed record CharacterReview(
    string CharacterId,
    string DisplayName,
    int PassageCount,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> Samples,
    IReadOnlyList<SourceSpan> Spans,
    IReadOnlyList<string> OriginalIds);

public sealed record WorkerMeasurements(long? PeakWorkingSetBytes, double? ElapsedSeconds);

/// <summary>
/// The normalized analysis result: characters ranked by descending dialogue-passage count with
/// stable-identity tie-break. Identities are whole-book and spans point into included chapters.
/// </summary>
public sealed class AnalysisResult
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
    };

    private AnalysisResult(IReadOnlyList<CharacterReview> characters, WorkerMeasurements? measurements)
    {
        Characters = characters;
        Measurements = measurements;
    }

    public IReadOnlyList<CharacterReview> Characters { get; }

    public WorkerMeasurements? Measurements { get; }

    /// <summary>
    /// The canonical ranking: descending dialogue-passage count, stable identity tie-break.
    /// BookNLP identities are numeric cluster ids, so ties break numerically ("8" before "23"
    /// before "31"), never lexicographically; non-numeric ids sort after all numeric ones, then
    /// ordinally.
    /// </summary>
    internal static IReadOnlyList<CharacterReview> Ranked(IEnumerable<CharacterReview> characters) =>
        characters
            .OrderByDescending(character => character.PassageCount)
            .ThenBy(character => long.TryParse(character.CharacterId, out long numericId) ? numericId : long.MaxValue)
            .ThenBy(character => character.CharacterId, StringComparer.Ordinal)
            .ToArray();

    /// <summary>A re-ranked copy of this result with the given rows; measurements are kept.</summary>
    internal AnalysisResult WithCharacters(IEnumerable<CharacterReview> characters) =>
        new(Ranked(characters), Measurements);

    public static AnalysisResult FromJson(string json, string sourceName)
    {
        RawResult? raw;
        try
        {
            raw = JsonSerializer.Deserialize<RawResult>(json, Options);
        }
        catch (JsonException error)
        {
            throw new AnalysisFailedException($"Malformed analysis result in {sourceName}: {error.Message}", AnalysisFailureKind.MalformedResponse);
        }
        if (raw?.Characters is null)
            throw new AnalysisFailedException($"Analysis result in {sourceName} has no character list.", AnalysisFailureKind.MalformedResponse);

        List<CharacterReview> characters = [];
        foreach (RawCharacter character in raw.Characters)
        {
            string characterId = character.CharacterId
                ?? throw new AnalysisFailedException($"Character without identity in {sourceName}.", AnalysisFailureKind.MalformedResponse);
            characters.Add(new CharacterReview(
                characterId,
                character.DisplayName ?? "Unknown",
                character.PassageCount,
                character.Aliases ?? [],
                character.Samples ?? [],
                (character.Spans ?? []).Select(span => new SourceSpan(span.SpineIndex, span.SourceHref ?? "", span.CharStart, span.CharEnd)).ToArray(),
                [characterId]));
        }
        return new AnalysisResult(Ranked(characters), raw.Measurements);
    }

    private sealed class RawResult
    {
        [JsonPropertyName("characters")]
        public RawCharacter[]? Characters { get; set; }

        [JsonPropertyName("measurements")]
        public WorkerMeasurements? Measurements { get; set; }
    }

    private sealed class RawCharacter
    {
        [JsonPropertyName("character_id")]
        public string? CharacterId { get; set; }

        [JsonPropertyName("display_name")]
        public string? DisplayName { get; set; }

        [JsonPropertyName("passage_count")]
        public int PassageCount { get; set; }

        [JsonPropertyName("aliases")]
        public string[]? Aliases { get; set; }

        [JsonPropertyName("samples")]
        public string[]? Samples { get; set; }

        [JsonPropertyName("spans")]
        public RawSpan[]? Spans { get; set; }
    }

    private sealed class RawSpan
    {
        [JsonPropertyName("spine_index")]
        public int SpineIndex { get; set; }

        [JsonPropertyName("source_href")]
        public string? SourceHref { get; set; }

        [JsonPropertyName("char_start")]
        public int CharStart { get; set; }

        [JsonPropertyName("char_end")]
        public int CharEnd { get; set; }
    }
}
