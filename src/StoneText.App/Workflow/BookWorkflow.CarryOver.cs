using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>The carry-over source, candidate decisions, and explicit apply/drop/refresh commands.</summary>
public sealed partial class BookWorkflow
{
    private static readonly IReadOnlySet<VoiceReference> NoReservedVoices = new HashSet<VoiceReference>();

    private readonly object _carryOverPersistLock = new();

    internal void AttachCarryOver(string conversionId, CarryOverSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        bool attached = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.Import?.ConversionId != conversionId)
                return;
            facts.CarryOver = source;
            attached = true;
            facts.CarryOverReview = null;
            facts.CarriedCast = null;
        });
        if (attached)
            PersistCarryOver();
        Log.Information(
            "Carry over {BookEvent}: {ConversionId} source {SourceFileName} ({Attached}).",
            "carry-over-attached",
            conversionId,
            source.FileName,
            attached);
    }

    public void SelectCertainCarryOver()
    {
        bool mutated = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.CarryOverReview is not { } review)
                return;
            CarryOverCandidate[] candidates = review.Candidates
                .Select(candidate => candidate.IsCertain && candidate.CanSelect
                    ? candidate with { Selected = true }
                    : candidate)
                .ToArray();
            facts.CarryOverReview = review with { Candidates = candidates, Pending = true };
            mutated = true;
        });
        if (mutated)
            PersistCarryOver();
    }

    public bool SetCarryOverCandidateSelected(string roleKey, bool selected)
    {
        bool changed = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.CarryOverReview is not { } review)
                return;
            var candidates = review.Candidates.ToList();
            int index = candidates.FindIndex(candidate => candidate.RoleKey == roleKey);
            if (index < 0)
                return;
            CarryOverCandidate candidate = candidates[index];
            if (selected && !candidate.CanSelect)
                return;
            candidates[index] = candidate with { Selected = selected };
            CarryOverReview updated = review with { Candidates = candidates };
            facts.CarryOverReview = updated with { Pending = updated.HasSelectedPending || updated.HasStaleApplied };
            changed = true;
        });
        if (changed)
            PersistCarryOver();
        return changed;
    }

    public bool ApplySelectedCarryOver()
    {
        bool applied = false;
        bool mutated = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.CarryOverReview is not { } review)
                return;
            CarryOverApplyResult result = CarriedCast.ApplySelected(
                review,
                ReadCastCore(facts),
                _excludedVoices(),
                _providers,
                facts.Assignments,
                facts.CarriedCast);
            facts.CarryOverReview = result.Review;
            if (result.Applied)
            {
                applied = true;
                facts.CarriedCast = result.Layer;
                foreach (CarryOverCandidate candidate in result.Review.Candidates.Where(candidate => candidate.Applied))
                    facts.CastingNotes.Remove(candidate.CharacterId);
            }
            mutated = true;
        });
        if (mutated)
            PersistCarryOver();
        return applied;
    }

    public bool DropCarriedVoice(string roleKey)
    {
        bool dropped = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.CarryOverReview is not { } review)
                return;
            var candidates = review.Candidates.ToList();
            int index = candidates.FindIndex(candidate => candidate.RoleKey == roleKey && candidate.Applied);
            if (index < 0)
                return;
            CarryOverCandidate candidate = candidates[index];
            if (candidate.PreviousAssignment is { } previous)
                facts.Assignments[roleKey] = previous;
            else
                facts.Assignments.Remove(roleKey);
            facts.CastingNotes.Remove(roleKey);
            candidates[index] = candidate with
            {
                Selected = false,
                Applied = false,
                Stale = false,
                Dropped = true,
                Replaced = false,
                ConflictReason = null,
            };
            facts.CarriedCast = facts.CarriedCast?.WithoutRow(roleKey);
            CarryOverReview updated = review with { Candidates = candidates };
            facts.CarryOverReview = updated with
            {
                Pending = updated.HasSelectedPending || updated.HasStaleApplied,
            };
            dropped = true;
        });
        if (dropped)
            PersistCarryOver();
        return dropped;
    }

    public bool ReconfirmCarriedVoice(string roleKey)
    {
        bool reconfirmed = false;
        bool mutated = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.CarryOverReview is not { } review)
                return;
            var candidates = review.Candidates.ToList();
            int index = candidates.FindIndex(candidate => candidate.RoleKey == roleKey && candidate.Applied && candidate.Stale);
            if (index < 0)
                return;
            CarryOverCandidate candidate = candidates[index];
            CastSnapshot cast = ReadCastCore(facts);
            CastRole? role = cast.Roles.FirstOrDefault(current =>
                current.Kind == CastRoleKind.Character && current.CharacterId == candidate.CharacterId);
            if (role is null || candidate.Voice is not { } voice || candidate.Provenance is not { } provenance)
            {
                candidates[index] = candidate with { ConflictReason = "The accepted character or voice is no longer available." };
                facts.CarryOverReview = review with { Candidates = candidates };
                mutated = true;
                return;
            }
            string? reason = CarryOverReviewBuilder.ValidateVoice(
                role, voice, provenance, cast, _excludedVoices(), _providers, NoReservedVoices);
            if (reason is not null)
            {
                candidates[index] = candidate with { ConflictReason = reason };
                facts.CarryOverReview = review with { Candidates = candidates };
                mutated = true;
                return;
            }
            candidates[index] = candidate with { Stale = false, ConflictReason = null };
            if (facts.CarriedCast?.Rows.FirstOrDefault(row => row.RoleKey == roleKey) is { } row)
                facts.CarriedCast = facts.CarriedCast.WithRow(row with { Stale = false });
            CarryOverReview updated = review with { Candidates = candidates };
            facts.CarryOverReview = updated with
            {
                Pending = updated.HasSelectedPending || updated.HasStaleApplied,
            };
            mutated = true;
            reconfirmed = true;
        });
        if (mutated)
            PersistCarryOver();
        return reconfirmed;
    }

    public bool RefreshCarryOverMatches()
    {
        bool refreshed = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.Analysis is not { } analysis || facts.CarryOver is not { } source)
                return;
            CastSnapshot cast = ReadCastCore(facts);
            CarryOverReview fresh = CarryOverReviewBuilder.Build(
                analysis, source, cast, _excludedVoices(), _providers);
            CarryOverReview? previous = facts.CarryOverReview;
            facts.CarryOverReview = previous is null || facts.CarriedCast is null
                ? fresh
                : CarryOverReviewBuilder.Refresh(previous, fresh, facts.CarriedCast);
            refreshed = true;
        });
        if (refreshed)
            PersistCarryOver();
        return refreshed;
    }

    internal static void MarkCarryOverStale(BookFacts facts, IEnumerable<string> characterIds)
    {
        if (facts.CarryOverReview is not { } review)
            return;
        HashSet<string> ids = characterIds.ToHashSet(StringComparer.Ordinal);
        CarryOverCandidate[] candidates = review.Candidates
            .Select(candidate => candidate.Applied && ids.Contains(candidate.CharacterId)
                ? candidate with
                {
                    Stale = true,
                    ConflictReason = "The review changed after this voice was accepted. Refresh matches, then reconfirm or drop it.",
                }
                : candidate)
            .ToArray();
        facts.CarryOverReview = review with { Candidates = candidates, Pending = true };
        if (facts.CarriedCast is { } layer)
        {
            foreach (CarryOverCandidate candidate in candidates.Where(candidate => candidate.Applied && candidate.Stale))
            {
                CarriedCastRow? row = layer.Rows.FirstOrDefault(current => current.PreviousCharacterId == candidate.SourceCharacterId);
                if (row is not null)
                    layer = layer.WithRow(row with { Stale = true });
            }
            facts.CarriedCast = layer;
        }
    }

    internal static void ReconcileCarriedReview(BookFacts facts, string roleKey, VoiceReference voice)
    {
        if (facts.CarryOverReview is not { } review)
            return;
        var candidates = review.Candidates.ToList();
        int index = candidates.FindIndex(candidate => candidate.RoleKey == roleKey && candidate.Applied);
        if (index < 0)
            return;
        CarryOverCandidate candidate = candidates[index];
        if (voice == candidate.Voice)
        {
            candidates[index] = candidate with
            {
                Provenance = VoiceProvenance.Manual,
                Stale = false,
                ConflictReason = null,
            };
            if (facts.CarriedCast?.Rows.FirstOrDefault(row => row.RoleKey == roleKey) is { } row)
                facts.CarriedCast = facts.CarriedCast.WithRow(row with { Provenance = VoiceProvenance.Manual, Stale = false });
        }
        else
        {
            candidates[index] = candidate with
            {
                Selected = false,
                Applied = false,
                Stale = false,
                Replaced = true,
                ConflictReason = "A manual voice choice replaced this carried match.",
            };
            facts.CarriedCast = facts.CarriedCast?.WithoutRow(roleKey);
        }
        CarryOverReview updated = review with { Candidates = candidates };
        facts.CarryOverReview = updated with
        {
            Pending = updated.HasSelectedPending || updated.HasStaleApplied,
        };
    }

    internal int ApplyCarryOverSemanticMatches(
        CarryOverReview expected,
        IReadOnlyList<CarryOverSemanticMatch> matches)
    {
        int promoted = 0;
        bool mutated = false;
        _state.UpdateIfUnlocked(facts =>
        {
            CarryOverSemanticRunner.Validate(expected, matches);
            if (facts.CarryOverReview is not { } current
                || !string.Equals(current.SourcePath, expected.SourcePath, StringComparison.Ordinal))
            {
                throw new CarryOverSemanticException("The carry-over review changed while semantic help was running.");
            }
            IReadOnlyList<CarryOverSemanticMatch> validated = CarryOverSemanticRunner.Validate(current, matches);
            var candidates = current.Candidates.ToList();
            foreach (CarryOverSemanticMatch match in validated)
            {
                if (match.Decision != CarryOverSemanticDecision.Match || match.Confidence != CarryOverSemanticConfidence.High)
                    continue;
                int index = candidates.FindIndex(candidate =>
                    candidate.CharacterId == match.CharacterId
                    && candidate.SourceCharacterId == match.SourceCharacterId
                    && candidate.SemanticEligible);
                if (index < 0)
                    continue;
                candidates[index] = candidates[index] with
                {
                    SemanticPromoted = true,
                    SemanticEvidence = match.Evidence,
                };
                promoted++;
            }
            facts.CarryOverReview = current with { Candidates = candidates };
            mutated = true;
        });
        if (!mutated)
            throw new CarryOverSemanticException(
                "The book became locked while semantic carry-over help was running; the matches were not applied.");
        PersistCarryOver();
        return promoted;
    }

    private void PersistCarryOver()
    {
        lock (_carryOverPersistLock)
        {
            var snapshot = _state.Read(facts => (facts.Import?.Tree, facts.CarryOverReview));
            if (snapshot.Tree is not { } tree)
                return;
            try
            {
                if (snapshot.CarryOverReview is { } review)
                    CarryOverReviewStore.Save(tree, review);
                else
                    CarryOverReviewStore.Delete(tree);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                Log.Warning(
                    failure,
                    "Carry over {BookEvent}: writing {Path} failed; the in-memory review stays in place.",
                    "carry-over-persist-failed",
                    tree.At("carry-over.json"));
            }
        }
    }
}
