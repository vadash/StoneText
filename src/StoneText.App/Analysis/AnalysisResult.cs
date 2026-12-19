using System.Text.Json;
using System.Text.Json.Serialization;
using StoneText.App.Speech;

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

public sealed record SourceSpan(int SpineIndex, int CharStart, int CharEnd);

/// <summary>
/// One Stage 1 block that still failed validation after its retry: the chapter spine index and
/// the block index within the book. Its keyed sentences are unknown spans; the run continues.
/// </summary>
public sealed record FailedAnalysisBlock(int SpineIndex, int BlockIndex);

/// <summary>
/// A character's voice-suitability preference for a casting pass: male, female, or
/// unrestricted. It is never a claim about the character's gender identity.
/// </summary>
public enum CastingPreference
{
    Male,
    Female,
    Unrestricted,
}

/// <summary>Where a character's effective casting preference came from: the pronoun evidence,
/// the gender tag, an explicit user choice, or nowhere when none exists.</summary>
public enum PreferenceSource
{
    None,
    Pronouns,
    GenderTag,
    User,
}

/// <summary>The shape of a row's raw referential pronoun evidence.</summary>
public enum EvidenceStatus
{
    Absent,
    Consistent,
    Tied,
    Conflicting,
}

/// <summary>
/// One reviewed character: stable identity, dialogue-passage count, aliases, samples, spans,
/// and every original identity retained across manual merges (an unmerged row lists only its own).
/// PronounsByOriginalId keeps each original's raw referential pronoun counts,
/// GenderTagByOriginalId its online gender tag, AgeTagsByOriginalId its online age tag, and
/// Overrides the explicit per-original casting preferences; the evidence status, suggestion,
/// effective preference, and coarse age derive from them on read.
/// </summary>
public sealed record CharacterReview(
    string CharacterId,
    string DisplayName,
    int PassageCount,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> Samples,
    IReadOnlyList<SourceSpan> Spans,
    IReadOnlyList<string> OriginalIds,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> PronounsByOriginalId,
    IReadOnlyDictionary<string, string> GenderTagByOriginalId,
    IReadOnlyDictionary<string, CastingPreference> Overrides,
    IReadOnlyDictionary<string, string>? AgeTagsByOriginalId = null)
{
    private static readonly HashSet<string> MalePronouns = new(StringComparer.OrdinalIgnoreCase) { "he", "him", "his" };
    private static readonly HashSet<string> FemalePronouns = new(StringComparer.OrdinalIgnoreCase) { "she", "her" };

    // he/him/his and she/her are the only evidence families; "hers" is deliberately excluded,
    // matching the literal evidence contract that names the female family she/her only. The
    // worker surfaces pronouns in raw source case ("He", "SHE"), so families match
    // case-insensitively while the raw surfaces stay recorded exactly as they arrived.
    // Only these two families count: a surface outside them is ignored, so it never sets a
    // family and never vetoes one. Counts decide presence only, never confidence.
    private static (EvidenceStatus Status, CastingPreference Family) ClassifyPronouns(
        IReadOnlyDictionary<string, int> counts)
    {
        int male = 0;
        int female = 0;
        foreach ((string surface, int count) in counts)
        {
            if (count <= 0)
                continue;
            if (MalePronouns.Contains(surface))
                male += count;
            else if (FemalePronouns.Contains(surface))
                female += count;
        }
        if (male > 0 && female > 0)
            return (male == female ? EvidenceStatus.Tied : EvidenceStatus.Conflicting, CastingPreference.Unrestricted);
        if (male > 0)
            return (EvidenceStatus.Consistent, CastingPreference.Male);
        if (female > 0)
            return (EvidenceStatus.Consistent, CastingPreference.Female);
        return (EvidenceStatus.Absent, CastingPreference.Unrestricted);
    }

    // The online gender tag carries the same two families as the pronoun rule. "unknown", a
    // missing tag, and any other surface are absent evidence, so they never set a family and
    // never veto one.
    private static (EvidenceStatus Status, CastingPreference Family) ClassifyGenderTag(string? tag)
    {
        string? normalized = tag?.Trim();
        if (string.Equals(normalized, "male", StringComparison.OrdinalIgnoreCase))
            return (EvidenceStatus.Consistent, CastingPreference.Male);
        if (string.Equals(normalized, "female", StringComparison.OrdinalIgnoreCase))
            return (EvidenceStatus.Consistent, CastingPreference.Female);
        return (EvidenceStatus.Absent, CastingPreference.Unrestricted);
    }

    /// <summary>
    /// The merged evidence class: the one class when every original agrees, otherwise
    /// conflicting. Differing classes include absent evidence beside a family.
    /// </summary>
    private static (EvidenceStatus Status, CastingPreference Family) Merge(
        IEnumerable<(EvidenceStatus Status, CastingPreference Family)> classified)
    {
        (EvidenceStatus Status, CastingPreference Family)? agreed = null;
        foreach ((EvidenceStatus Status, CastingPreference Family) current in classified)
        {
            if (agreed is null)
                agreed = current;
            else if (agreed.Value != current)
                return (EvidenceStatus.Conflicting, CastingPreference.Unrestricted);
        }
        return agreed ?? (EvidenceStatus.Absent, CastingPreference.Unrestricted);
    }

    private bool HasPronounEvidence =>
        PronounsByOriginalId.Values.Any(counts => ClassifyPronouns(counts).Status != EvidenceStatus.Absent);

    private bool HasGenderTagEvidence =>
        GenderTagByOriginalId.Values.Any(tag => ClassifyGenderTag(tag).Status != EvidenceStatus.Absent);

    private (EvidenceStatus Status, CastingPreference Family) PronounEvidence =>
        Merge(PronounsByOriginalId.Values.Select(ClassifyPronouns));

    private (EvidenceStatus Status, CastingPreference Family) GenderTagEvidence =>
        Merge(GenderTagByOriginalId.Values.Select(ClassifyGenderTag));

    // Both kinds present merge only when each kind is consistent on the same family; any other
    // pairing of the two kinds is conflicting, so a family is suggested only on agreement.
    private (EvidenceStatus Status, CastingPreference Family) MergedEvidence
    {
        get
        {
            if (HasPronounEvidence && HasGenderTagEvidence)
            {
                (EvidenceStatus Status, CastingPreference Family) pronouns = PronounEvidence;
                (EvidenceStatus Status, CastingPreference Family) tag = GenderTagEvidence;
                return pronouns.Status == EvidenceStatus.Consistent
                    && tag.Status == EvidenceStatus.Consistent
                    && pronouns.Family == tag.Family
                    ? (EvidenceStatus.Consistent, pronouns.Family)
                    : (EvidenceStatus.Conflicting, CastingPreference.Unrestricted);
            }

            if (HasPronounEvidence)
                return PronounEvidence;
            return HasGenderTagEvidence
                ? GenderTagEvidence
                : (EvidenceStatus.Absent, CastingPreference.Unrestricted);
        }
    }

    /// <summary>
    /// The merged evidence: the one evidence class when every original's evidence agrees,
    /// otherwise conflicting. The pronoun evidence and the gender tag merge when both are
    /// consistent on the same family; any other pairing of the two kinds is conflicting.
    /// Merged originals disagree whenever any class differs, so a male-suggested and an
    /// evidence-absent original are already conflicting.
    /// </summary>
    public EvidenceStatus Evidence => MergedEvidence.Status;

    /// <summary>
    /// The evidence suggestion: a family only when the merged evidence is consistent on it,
    /// whether the evidence came from one kind or from both kinds agreeing.
    /// </summary>
    public CastingPreference Suggestion =>
        MergedEvidence.Status == EvidenceStatus.Consistent
            ? MergedEvidence.Family
            : CastingPreference.Unrestricted;

    /// <summary>
    /// The effective preference: the explicit override when the originals carry exactly one
    /// distinct value, unrestricted when distinct explicit overrides collide, otherwise the
    /// evidence suggestion.
    /// </summary>
    public CastingPreference Preference
    {
        get
        {
            CastingPreference? single = null;
            foreach (CastingPreference value in Overrides.Values)
            {
                if (single is null)
                    single = value;
                else if (single != value)
                    return CastingPreference.Unrestricted;
            }
            return single ?? Suggestion;
        }
    }

    /// <summary>
    /// The coarse age bucket: the one known bucket carrying a strict plurality of the
    /// originals' age tags, or unknown when no tag is known or the known tags tie. An absent
    /// tag map (a checkpoint written before the field existed) reads unknown.
    /// </summary>
    public VoiceAge Age
    {
        get
        {
            if (AgeTagsByOriginalId is null || AgeTagsByOriginalId.Count == 0)
                return VoiceAge.Unknown;
            VoiceAge best = VoiceAge.Unknown;
            int bestCount = 0;
            bool tied = false;
            foreach (VoiceAge bucket in Enum.GetValues<VoiceAge>())
            {
                if (bucket == VoiceAge.Unknown)
                    continue;
                int count = 0;
                foreach (string tag in AgeTagsByOriginalId.Values)
                {
                    if (VoiceAgeText.Parse(tag) == bucket)
                        count++;
                }
                if (count > bestCount)
                {
                    best = bucket;
                    bestCount = count;
                    tied = false;
                }
                else if (count == bestCount && count > 0)
                {
                    tied = true;
                }
            }
            return tied || bestCount == 0 ? VoiceAge.Unknown : best;
        }
    }

    /// <summary>
    /// Where the effective preference came from: an explicit override is the user's choice, a
    /// suggested family names the pronoun kind when pronoun evidence is present (including when
    /// both kinds agree), otherwise the gender tag, and no suggestion leaves no source.
    /// </summary>
    public PreferenceSource PreferenceSource
    {
        get
        {
            if (Overrides.Count > 0)
                return PreferenceSource.User;
            if (Suggestion == CastingPreference.Unrestricted)
                return PreferenceSource.None;
            return HasPronounEvidence ? PreferenceSource.Pronouns : PreferenceSource.GenderTag;
        }
    }
}

/// <summary>
/// One ordered entry of the book's dialogue-passage sequence: the chapter-local span and the
/// character id it is currently attributed to, or null for an unattributed passage. Unknown
/// passages occupy a dialogue turn but are never casting nodes.
/// </summary>
internal sealed record DialoguePassage(SourceSpan Span, string? CharacterId);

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

    private AnalysisResult(IReadOnlyList<CharacterReview> characters, WorkerMeasurements? measurements,
        IReadOnlyList<SourceSpan> unknownSpans, IReadOnlyList<FailedAnalysisBlock>? failedBlocks = null)
    {
        Characters = characters;
        Measurements = measurements;
        UnknownSpans = unknownSpans;
        FailedBlocks = failedBlocks ?? [];
    }

    public IReadOnlyList<CharacterReview> Characters { get; }

    public WorkerMeasurements? Measurements { get; }

    /// <summary>
    /// The Stage 1 blocks that still failed after their retry. The property is additive and
    /// optional, so a restored checkpoint yields an empty list.
    /// </summary>
    public IReadOnlyList<FailedAnalysisBlock> FailedBlocks { get; }

    /// <summary>
    /// The unattributed dialogue passages, in worker output order. Empty when the worker
    /// predated the field: the property is additive and optional by protocol.
    /// </summary>
    public IReadOnlyList<SourceSpan> UnknownSpans { get; }

    /// <summary>
    /// The canonical ranking: descending dialogue-passage count, stable identity tie-break.
    /// BookNLP identities are numeric cluster ids, so ties break numerically ("8" before "23"
    /// before "31"), never lexicographically; non-numeric ids sort after all numeric ones, then
    /// ordinally.
    /// </summary>
    internal static IReadOnlyList<CharacterReview> Ranked(IEnumerable<CharacterReview> characters) =>
        characters
            .OrderByDescending(character => character.PassageCount)
            .ThenBy(IdentityRank)
            .ThenBy(character => character.CharacterId, StringComparer.Ordinal)
            .ToArray();

    /// <summary>The stable-identity tie-break key: numeric ids in numeric order, the rest after.</summary>
    internal static long IdentityRank(CharacterReview character) =>
        long.TryParse(character.CharacterId, out long numericId) ? numericId : long.MaxValue;

    /// <summary>
    /// The one internal construction seam from built review rows and unknown spans: applies the
    /// canonical ranking and keeps the worker measurements when one was reported.
    /// </summary>
    internal static AnalysisResult FromRows(
        IReadOnlyList<CharacterReview> characters,
        IReadOnlyList<SourceSpan> unknownSpans,
        WorkerMeasurements? measurements = null,
        IReadOnlyList<FailedAnalysisBlock>? failedBlocks = null) =>
        new(Ranked(characters), measurements, unknownSpans, failedBlocks);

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
            IReadOnlyList<string> originalIds = character.OriginalIds is { Length: > 0 } ids
                ? ids
                : [characterId];
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> pronouns =
                character.PronounsByOriginalId is { } byOriginal
                    ? byOriginal.ToDictionary(
                        entry => entry.Key,
                        entry => (IReadOnlyDictionary<string, int>)entry.Value,
                        StringComparer.Ordinal)
                    : new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
                    {
                        [characterId] = character.Pronouns ?? new Dictionary<string, int>(),
                    };
            IReadOnlyDictionary<string, string> ageTags =
                character.AgeTags is { } tags
                    ? new Dictionary<string, string>(tags, StringComparer.Ordinal)
                    : character.Age is { } ageWord
                        ? new Dictionary<string, string>(StringComparer.Ordinal) { [characterId] = ageWord }
                        : new Dictionary<string, string>(StringComparer.Ordinal);
            characters.Add(new CharacterReview(
                characterId,
                character.DisplayName ?? "Unknown",
                character.PassageCount,
                character.Aliases ?? [],
                character.Samples ?? [],
                (character.Spans ?? []).Select(span => new SourceSpan(span.SpineIndex, span.CharStart, span.CharEnd)).ToArray(),
                originalIds,
                pronouns,
                character.GenderTags ?? new Dictionary<string, string>(),
                character.Overrides ?? new Dictionary<string, CastingPreference>(),
                ageTags));
        }
        IReadOnlyList<SourceSpan> unknownSpans = (raw.UnknownSpans ?? [])
            .Select(span => new SourceSpan(span.SpineIndex, span.CharStart, span.CharEnd))
            .ToArray();
        return FromRows(characters, unknownSpans, raw.Measurements);
    }

    /// <summary>
    /// The durable checkpoint document, in the same snake-case shape <see cref="FromJson"/>
    /// reads. It carries every row's spans, original identities, pronoun counts, gender tags, and
    /// explicit overrides, so a restored review row keeps the evidence and preference it showed.
    /// </summary>
    public string ToJson() => JsonSerializer.Serialize(
        new RawResult
        {
            Characters = Characters.Select(character => new RawCharacter
            {
                CharacterId = character.CharacterId,
                DisplayName = character.DisplayName,
                PassageCount = character.PassageCount,
                Aliases = [.. character.Aliases],
                Samples = [.. character.Samples],
                Spans = [.. character.Spans.Select(span => new RawSpan
                {
                    SpineIndex = span.SpineIndex,
                    CharStart = span.CharStart,
                    CharEnd = span.CharEnd,
                })],
                OriginalIds = [.. character.OriginalIds],
                PronounsByOriginalId = character.PronounsByOriginalId.ToDictionary(
                    entry => entry.Key,
                    entry => new Dictionary<string, int>(entry.Value, StringComparer.Ordinal),
                    StringComparer.Ordinal),
                GenderTags = new Dictionary<string, string>(character.GenderTagByOriginalId, StringComparer.Ordinal),
                Overrides = new Dictionary<string, CastingPreference>(character.Overrides, StringComparer.Ordinal),
                Age = VoiceAgeText.Word(character.Age),
                AgeTags = character.AgeTagsByOriginalId is { } tags
                    ? new Dictionary<string, string>(tags, StringComparer.Ordinal)
                    : new Dictionary<string, string>(StringComparer.Ordinal),
            }).ToArray(),
            Measurements = Measurements,
            UnknownSpans = [.. UnknownSpans.Select(span => new RawSpan
            {
                SpineIndex = span.SpineIndex,
                CharStart = span.CharStart,
                CharEnd = span.CharEnd,
            })],
        },
        Options);

    /// <summary>
    /// The ordered dialogue-passage sequence over the current review rows: every attributed
    /// quote span carries its current row's character id (post-merge unions are exact — each
    /// quote lives in exactly one current row) and every unattributed passage carries null.
    /// Ordered by (spine index, char start, char end) with the character id as the final
    /// deterministic tie-break (null last, then ordinal), so identical inputs always produce
    /// the identical sequence.
    /// </summary>
    internal IReadOnlyList<DialoguePassage> DialoguePassages()
    {
        IEnumerable<DialoguePassage> attributed = Characters.SelectMany(
            character => character.Spans.Select(span => new DialoguePassage(span, character.CharacterId)));
        IEnumerable<DialoguePassage> unknown = UnknownSpans.Select(span => new DialoguePassage(span, null));
        return attributed.Concat(unknown)
            .OrderBy(passage => passage.Span.SpineIndex)
            .ThenBy(passage => passage.Span.CharStart)
            .ThenBy(passage => passage.Span.CharEnd)
            .ThenBy(passage => passage.CharacterId is null ? 1 : 0)
            .ThenBy(passage => passage.CharacterId ?? "", StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>A re-ranked copy of this result with the given rows; measurements are kept.</summary>
    internal AnalysisResult WithCharacters(IEnumerable<CharacterReview> characters) =>
        new(Ranked(characters), Measurements, UnknownSpans, FailedBlocks);

    /// <summary>A re-ranked copy of this result with the given rows and unknown spans; measurements are kept.</summary>
    internal AnalysisResult WithCharacters(IEnumerable<CharacterReview> characters, IReadOnlyList<SourceSpan> unknownSpans) =>
        new(Ranked(characters), Measurements, unknownSpans, FailedBlocks);

    private sealed class RawResult
    {
        [JsonPropertyName("characters")]
        public RawCharacter[]? Characters { get; set; }

        [JsonPropertyName("measurements")]
        public WorkerMeasurements? Measurements { get; set; }

        [JsonPropertyName("unknown_spans")]
        public RawSpan[]? UnknownSpans { get; set; }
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

        [JsonPropertyName("pronouns")]
        public Dictionary<string, int>? Pronouns { get; set; }

        [JsonPropertyName("original_ids")]
        public string[]? OriginalIds { get; set; }

        [JsonPropertyName("pronouns_by_original_id")]
        public Dictionary<string, Dictionary<string, int>>? PronounsByOriginalId { get; set; }

        [JsonPropertyName("gender_tags")]
        public Dictionary<string, string>? GenderTags { get; set; }

        [JsonPropertyName("overrides")]
        public Dictionary<string, CastingPreference>? Overrides { get; set; }

        [JsonPropertyName("age")]
        public string? Age { get; set; }

        [JsonPropertyName("age_tags")]
        public Dictionary<string, string>? AgeTags { get; set; }
    }

    private sealed class RawSpan
    {
        [JsonPropertyName("spine_index")]
        public int SpineIndex { get; set; }


        [JsonPropertyName("char_start")]
        public int CharStart { get; set; }

        [JsonPropertyName("char_end")]
        public int CharEnd { get; set; }
    }
}
