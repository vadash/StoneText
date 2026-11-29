using StoneText.App.Speech;

namespace StoneText.App.Workflow;

internal sealed record CarryOverApplyResult(
    bool Applied,
    CarryOverReview Review,
    CarriedCastLayer? Layer);

/// <summary>Applies explicitly selected review rows after one conflict-free validation pass.</summary>
internal static class CarriedCast
{
    internal static CarryOverApplyResult ApplySelected(
        CarryOverReview review,
        CastSnapshot cast,
        IReadOnlySet<VoiceReference> banned,
        TtsProviderRegistry providers,
        Dictionary<string, CastAssignment> assignments,
        CarriedCastLayer? layer)
    {
        CarryOverCandidate[] selected = review.Candidates
            .Where(candidate => candidate.Selected && !candidate.Applied && !candidate.Dropped && !candidate.Replaced && !candidate.Stale)
            .ToArray();
        if (selected.Length == 0)
            return new CarryOverApplyResult(false, review, layer);

        var plans = new List<(CarryOverCandidate Candidate, CastRole Role, VoiceReference Voice, VoiceProvenance Provenance, CastAssignment? Previous)>(selected.Length);
        var reasons = new Dictionary<CarryOverCandidate, string>();
        var reservedVoices = new HashSet<VoiceReference>();
        foreach (CarryOverCandidate candidate in selected)
        {
            CastRole? role = cast.Roles.FirstOrDefault(current =>
                current.Kind == CastRoleKind.Character && current.CharacterId == candidate.CharacterId);
            if (role is null)
            {
                reasons[candidate] = "The destination character is no longer in the cast.";
                continue;
            }
            if (candidate.Voice is not { } voice || candidate.Provenance is not { } provenance)
            {
                reasons[candidate] = "The source character has no voice assignment.";
                continue;
            }
            string? reason = CarryOverReviewBuilder.ValidateVoice(
                role, voice, provenance, cast, banned, providers, reservedVoices);
            if (reason is not null)
            {
                reasons[candidate] = reason;
                continue;
            }
            reservedVoices.Add(voice);
            plans.Add((candidate, role, voice, provenance, cast.StateOf(role)?.Assignment));
        }

        if (reasons.Count > 0)
        {
            CarryOverCandidate[] refused = review.Candidates
                .Select(candidate => reasons.TryGetValue(candidate, out string? reason)
                    ? candidate with { ConflictReason = reason }
                    : candidate)
                .ToArray();
            return new CarryOverApplyResult(false, review with { Candidates = refused, Pending = true }, layer);
        }

        var candidates = review.Candidates.ToList();
        foreach ((CarryOverCandidate candidate, CastRole role, VoiceReference voice, VoiceProvenance provenance, CastAssignment? previous) in plans)
        {
            assignments[role.RoleKey] = new CastAssignment(voice, provenance);
            int index = candidates.FindIndex(current => current == candidate);
            candidates[index] = candidate with
            {
                Selected = true,
                Applied = true,
                Stale = false,
                Dropped = false,
                Replaced = false,
                ConflictReason = null,
                PreviousAssignment = previous,
            };
            var row = new CarriedCastRow(
                role.RoleKey,
                role.CharacterId!,
                role.DisplayName,
                role.PassageCount,
                candidate.SourceCharacterId,
                candidate.SourceDisplayName,
                candidate.SourcePassageCount,
                candidate.MatchBand,
                candidate.Ambiguous,
                voice,
                provenance,
                DropReason: null,
                PreviousAssignment: previous);
            layer = layer is null
                ? new CarriedCastLayer(SourceFileName(review), [row], 1)
                : layer.WithRow(row);
        }

        CarryOverReview updated = review with { Candidates = candidates };
        return new CarryOverApplyResult(true, updated with { Pending = updated.HasStaleApplied }, layer);
    }

    internal static CarriedCastLayer? FromReview(CarryOverReview review)
    {
        CarriedCastRow[] rows = review.Candidates
            .Where(candidate => candidate.Applied && !candidate.Replaced && !candidate.Dropped && candidate.Voice is not null)
            .Select(candidate => new CarriedCastRow(
                candidate.CharacterId,
                candidate.CharacterId,
                candidate.DisplayName,
                candidate.PassageCount,
                candidate.SourceCharacterId,
                candidate.SourceDisplayName,
                candidate.SourcePassageCount,
                candidate.MatchBand,
                candidate.Ambiguous,
                candidate.Voice,
                candidate.Provenance,
                DropReason: null,
                PreviousAssignment: candidate.PreviousAssignment,
                Stale: candidate.Stale))
            .ToArray();
        return rows.Length == 0 ? null : new CarriedCastLayer(SourceFileName(review), rows, rows.Length);
    }

    private static string SourceFileName(CarryOverReview review) => Path.GetFileName(review.SourcePath);
}
