using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>The candidate review one successful analysis builds from an attached source.</summary>
internal sealed record CarryOverReview(
    string SourcePath,
    IReadOnlyList<CarryOverCandidate> Candidates,
    int MinorHiddenCount)
{
    internal bool Pending { get; init; } = true;
    internal int SelectedCount => Candidates.Count(candidate => candidate.Selected);
    internal int CertainCount => Candidates.Count(candidate => candidate.IsCertain);
    internal int UncertainCount => Candidates.Count(candidate => !candidate.IsCertain && IsVisible(candidate));
    internal bool HasSelectedPending => Candidates.Any(candidate => candidate.Selected && !candidate.Applied);
    internal bool HasStaleApplied => Candidates.Any(candidate => candidate.Applied && candidate.Stale);
    private static bool IsVisible(CarryOverCandidate candidate) => candidate.Eligible || candidate.ImportantUnmatched || candidate.Applied;
}

/// <summary>One destination candidate or important unmatched source issue.</summary>
internal sealed record CarryOverCandidate(
    string CharacterId,
    string SourceCharacterId,
    string DisplayName,
    string SourceDisplayName,
    int PassageCount,
    int SourcePassageCount,
    int SharedPassages,
    int DestinationRank,
    int SourceRank,
    CarryOverBand MatchBand,
    bool Ambiguous,
    bool Contaminated,
    bool Eligible,
    VoiceReference? Voice,
    VoiceProvenance? Provenance,
    string? ConflictReason,
    bool ImportantUnmatched = false,
    bool Selected = false,
    bool Applied = false,
    bool Stale = false,
    CastAssignment? PreviousAssignment = null,
    bool Dropped = false,
    bool Replaced = false,
    IReadOnlyList<string>? Aliases = null,
    IReadOnlyList<string>? SourceAliases = null,
    IReadOnlyList<string>? Samples = null,
    string? SemanticEvidence = null,
    bool SemanticPromoted = false,
    IReadOnlyList<string>? SourceSamples = null)
{
    internal bool IsCertain =>
        Eligible
        && !ImportantUnmatched
        && (MatchBand == CarryOverBand.Exact || SemanticPromoted)
        && !Ambiguous
        && !Contaminated
        && !Stale
        && !Dropped
        && !Replaced
        && Voice is not null
        && ConflictReason is null;

    internal string RoleKey => CharacterId.Length == 0 ? $"source:{SourceCharacterId}" : CharacterId;

    internal static string NameConflictReason(bool ambiguous, bool contaminated)
    {
        var reasons = new List<string>(2);
        if (ambiguous)
            reasons.Add("Name evidence is not one-to-one.");
        if (contaminated)
            reasons.Add("Distinctive aliases also match another character.");
        return string.Join(' ', reasons);
    }

    internal string NameConflictText => NameConflictReason(Ambiguous, Contaminated);

    internal bool CanSelect =>
        Eligible
        && !ImportantUnmatched
        && (MatchBand == CarryOverBand.Exact || (!Ambiguous && !Contaminated))
        && !Applied
        && !Stale
        && !Dropped
        && !Replaced
        && Voice is not null
        && (ConflictReason is null
            || (MatchBand == CarryOverBand.Exact && ConflictReason == NameConflictText));

    internal bool SemanticEligible =>
        Eligible
        && !IsCertain
        && !ImportantUnmatched
        && MatchBand == CarryOverBand.Alias
        && !Ambiguous
        && !Contaminated
        && !Applied
        && !Stale
        && !Dropped
        && !Replaced
        && Voice is not null
        && ConflictReason is null;

    internal string Evidence => SemanticEvidence ?? MatchBand switch
    {
        CarryOverBand.Exact => "Exact display-name match.",
        CarryOverBand.Alias => "Distinctive alias match.",
        _ => "Important source character has no destination match.",
    };
}
/// <summary>Builds and reconciles review candidates without changing the analyzed cast.</summary>
internal static class CarryOverReviewBuilder
{
    private const string ManualProvenance = "manual";
    private const string StaleReason = "The accepted match changed in the current review. Reconfirm it or drop it before conversion.";

    private static readonly HashSet<string> StaticRoleKeys = new(StringComparer.Ordinal)
    {
        "narrator",
        "fallback-female",
        "fallback-male",
        "unknown-speaker",
    };

    private static readonly IReadOnlySet<VoiceReference> NoReservedVoices = new HashSet<VoiceReference>();

    internal static CarryOverReview Build(
        AnalysisResult analysis,
        CarryOverSource source,
        CastSnapshot cast,
        IReadOnlySet<VoiceReference> banned,
        TtsProviderRegistry providers)
    {
        IReadOnlyList<CarryOverMatch> matches = CarryOverMatching.Match(analysis, source);
        Dictionary<string, CharacterReview> destinations = analysis.Characters
            .ToDictionary(character => character.CharacterId, StringComparer.Ordinal);
        CarriedCharacter[] rankedSources = CarryOverMatching.RankSource(source.Characters);
        Dictionary<string, int> sourceRanks = rankedSources
            .Select((character, index) => (character.CharacterId, Rank: index + 1))
            .ToDictionary(entry => entry.CharacterId, entry => entry.Rank, StringComparer.Ordinal);
        var candidates = new List<CarryOverCandidate>(matches.Count);
        var evidencedSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (CarryOverMatch match in matches)
        {
            CharacterReview destination = destinations[match.CharacterId];
            CastRole? role = cast.Roles.FirstOrDefault(candidate =>
                candidate.Kind == CastRoleKind.Character && candidate.CharacterId == match.CharacterId);
            evidencedSources.Add(match.Previous.CharacterId);
            (VoiceReference? voice, VoiceProvenance? provenance, string? voiceReason) =
                ResolveVoice(source, match.Previous.CharacterId, role, cast, banned, providers);
            string? reason = MatchReason(match, voiceReason);
            candidates.Add(new CarryOverCandidate(
                destination.CharacterId,
                match.Previous.CharacterId,
                destination.DisplayName,
                match.Previous.DisplayName,
                destination.PassageCount,
                match.Previous.PassageCount,
                match.SharedPassages,
                match.DestinationRank,
                sourceRanks[match.Previous.CharacterId],
                match.Band,
                match.Ambiguous,
                match.Contaminated,
                match.Eligible,
                voice,
                provenance,
                reason,
                Aliases: destination.Aliases,
                SourceAliases: match.Previous.Aliases,
                Samples: destination.Samples,
                SourceSamples: match.Previous.Samples));
        }

        for (int index = 0; index < rankedSources.Length; index++)
        {
            CarriedCharacter previous = rankedSources[index];
            int rank = index + 1;
            if (evidencedSources.Contains(previous.CharacterId)
                || CarryOverMatching.HasDestinationEvidence(analysis, previous)
                || !IsImportant(previous.PassageCount, rank))
            {
                continue;
            }
            candidates.Add(new CarryOverCandidate(
                CharacterId: "",
                SourceCharacterId: previous.CharacterId,
                DisplayName: "",
                SourceDisplayName: previous.DisplayName,
                PassageCount: 0,
                SourcePassageCount: previous.PassageCount,
                SharedPassages: 0,
                DestinationRank: 0,
                SourceRank: rank,
                MatchBand: CarryOverBand.None,
                Ambiguous: false,
                Contaminated: false,
                Eligible: false,
                Voice: null,
                Provenance: null,
                ConflictReason: "No destination character matches this important source character.",
                ImportantUnmatched: true,
                SourceAliases: previous.Aliases,
                SourceSamples: previous.Samples));
        }

        return new CarryOverReview(
            source.SourcePath ?? source.FileName,
            candidates,
            matches.Count(match => !match.Eligible));
    }

    internal static CarryOverReview Refresh(
        CarryOverReview previous,
        CarryOverReview fresh,
        CarriedCastLayer? layer)
    {
        var acceptedBySource = previous.Candidates
            .Where(candidate => candidate.Applied && !candidate.Replaced && !candidate.Dropped)
            .ToDictionary(candidate => candidate.SourceCharacterId, StringComparer.Ordinal);
        CarriedCastRow[] appliedRows = layer?.Rows.Where(row => row.Applied).ToArray() ?? [];
        var rowsBySource = appliedRows.ToDictionary(row => row.PreviousCharacterId, StringComparer.Ordinal);
        var consumedSources = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<CarryOverCandidate>(fresh.Candidates.Count + appliedRows.Length);
        foreach (CarryOverCandidate candidate in fresh.Candidates)
        {
            if (!rowsBySource.TryGetValue(candidate.SourceCharacterId, out CarriedCastRow? row)
                || row.RoleKey != candidate.CharacterId
                || !acceptedBySource.TryGetValue(candidate.SourceCharacterId, out CarryOverCandidate? accepted))
            {
                candidates.Add(candidate);
                continue;
            }

            consumedSources.Add(candidate.SourceCharacterId);
            bool changed = accepted.Stale || !SameAccepted(accepted, candidate);
            candidates.Add(candidate with
            {
                Selected = true,
                Applied = true,
                Stale = changed,
                Voice = row.Voice,
                Provenance = row.Provenance,
                PreviousAssignment = accepted.PreviousAssignment ?? row.PreviousAssignment,
                ConflictReason = changed
                    ? StaleReason + (candidate.ConflictReason is null ? "" : " " + candidate.ConflictReason)
                    : candidate.ConflictReason,
            });
        }

        foreach (CarriedCastRow row in appliedRows)
        {
            if (consumedSources.Contains(row.PreviousCharacterId))
                continue;
            CarryOverCandidate accepted = acceptedBySource[row.PreviousCharacterId];
            candidates.Add(accepted with
            {
                CharacterId = row.RoleKey,
                DisplayName = row.DisplayName,
                PassageCount = row.PassageCount,
                Selected = true,
                Applied = true,
                Stale = true,
                ConflictReason = "The accepted character is no longer in the current review. Reconfirm it or drop it before conversion.",
            });
        }

        CarryOverReview updated = fresh with
        {
            Candidates = candidates,
            MinorHiddenCount = candidates.Count(candidate => !candidate.Eligible && !candidate.ImportantUnmatched && !candidate.Applied),
        };
        return updated with { Pending = updated.HasSelectedPending || updated.HasStaleApplied };
    }

    internal static string? ValidateVoice(
        CastRole role,
        VoiceReference voice,
        VoiceProvenance provenance,
        CastSnapshot cast,
        IReadOnlySet<VoiceReference> banned,
        TtsProviderRegistry providers,
        IReadOnlySet<VoiceReference> reservedVoices)
    {
        VoiceFacts.VoiceFact facts = VoiceFacts.For(voice, cast.Catalog, providers);
        if (!facts.ProviderAvailable)
            return facts.AvailabilityReason ?? $"The {voice.Provider} provider cannot run.";
        if (facts.Record is null)
            return $"{voice.VoiceId} is not in the current voice catalog.";
        if (!facts.Record.Available)
            return facts.Record.ProblemReason ?? $"{voice.VoiceId} is not usable.";

        CastRoleState? holder = cast.RoleStates.FirstOrDefault(state =>
            state.Role.RoleKey != role.RoleKey && state.Assignment?.Voice == voice);
        if (holder is not null)
            return $"{holder.Role.DisplayName} already holds this voice.";
        if (reservedVoices.Contains(voice))
            return "Another selected carry-over candidate already uses this voice.";

        if (provenance == VoiceProvenance.Automatic)
        {
            return CastingEligibility.IneligibleVoiceReason(
                facts.Record,
                role.Preference ?? CastingPreference.Unrestricted,
                cast.Accents,
                banned,
                role.Age);
        }
        return null;
    }

    private static bool SameAccepted(CarryOverCandidate accepted, CarryOverCandidate fresh) =>
        accepted.CharacterId == fresh.CharacterId
        && accepted.SourceCharacterId == fresh.SourceCharacterId
        && accepted.DisplayName == fresh.DisplayName
        && accepted.SourceDisplayName == fresh.SourceDisplayName
        && accepted.PassageCount == fresh.PassageCount
        && accepted.SourcePassageCount == fresh.SourcePassageCount
        && accepted.SharedPassages == fresh.SharedPassages
        && accepted.DestinationRank == fresh.DestinationRank
        && accepted.SourceRank == fresh.SourceRank
        && accepted.MatchBand == fresh.MatchBand
        && accepted.Ambiguous == fresh.Ambiguous
        && accepted.Contaminated == fresh.Contaminated
        && accepted.Eligible == fresh.Eligible
        && accepted.Voice == fresh.Voice
        && accepted.Provenance == fresh.Provenance
        && accepted.ConflictReason == fresh.ConflictReason;

    private static bool IsImportant(int passages, int rank) => passages >= 50 || (passages >= 10 && rank <= 10);

    private static string? MatchReason(CarryOverMatch match, string? voiceReason)
    {
        var reasons = new List<string>(3);
        string nameReason = CarryOverCandidate.NameConflictReason(match.Ambiguous, match.Contaminated);
        if (nameReason.Length > 0)
            reasons.Add(nameReason);
        if (voiceReason is not null)
            reasons.Add(voiceReason);
        return reasons.Count == 0 ? null : string.Join(' ', reasons);
    }

    private static (VoiceReference? Voice, VoiceProvenance? Provenance, string? Reason) ResolveVoice(
        CarryOverSource source,
        string previousCharacterId,
        CastRole? role,
        CastSnapshot cast,
        IReadOnlySet<VoiceReference> banned,
        TtsProviderRegistry providers)
    {
        CarriedAssignment? previous = PreviousAssignment(source, previousCharacterId);
        if (previous is null)
            return (null, null, "The source character has no voice assignment.");
        if (role is null)
            return (null, null, "The destination character is no longer in the cast.");

        var voice = new VoiceReference(previous.Provider, previous.VoiceId);
        VoiceProvenance provenance = string.Equals(previous.Provenance, ManualProvenance, StringComparison.OrdinalIgnoreCase)
            ? VoiceProvenance.Manual
            : VoiceProvenance.Automatic;
        string? reason = ValidateVoice(role, voice, provenance, cast, banned, providers, NoReservedVoices);
        return (voice, provenance, reason);
    }

    private static CarriedAssignment? PreviousAssignment(CarryOverSource source, string previousCharacterId)
    {
        CarriedAssignment? byCharacter = null;
        foreach (CarriedAssignment assignment in source.Assignments)
        {
            if (StaticRoleKeys.Contains(assignment.Role))
                continue;
            if (string.Equals(assignment.Role, previousCharacterId, StringComparison.Ordinal))
                return assignment;
            if (byCharacter is null
                && string.Equals(assignment.CharacterId, previousCharacterId, StringComparison.Ordinal))
            {
                byCharacter = assignment;
            }
        }
        return byCharacter;
    }
}
