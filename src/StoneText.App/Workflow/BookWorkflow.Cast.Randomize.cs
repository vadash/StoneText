using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>Randomize: the recorded cast round, its offer, and the plan one press applies.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Opens one cast round and applies that round's plan. The plan covers every speaking role
    /// without a manual choice, meaning the characters, the narrator, and the unknown speaker, and
    /// a fallback row joins it only when readiness needs one: a participating provider must declare
    /// that a cast using it requires fallback voices. A multilingual or banned voice is never a
    /// candidate and never a fallback reservation, while a manual choice of one stays. An unneeded
    /// fallback row is emptied and reserves nothing, while a manual fallback choice always stays.
    /// Manual choices are never moved. A pass that would change nothing returns its plan and writes
    /// nothing: no round, no accent selection, no notes. Otherwise the accent selection is recorded,
    /// the plan is applied, and the round advances, so the same round over the same inputs
    /// reproduces the same cast while the next press genuinely changes the cast. Deterministic,
    /// never synthesizes, never starts a conversion. Throws when no analysis has run.
    /// </summary>
    public AutoCastResult Randomize(AccentSelection accents)
    {
        _state.RequireUnlocked("Randomizing the cast");
        return _state.Update(facts =>
        {
            RandomizeBundle bundle = BuildRandomizeCore(facts, accents);
            if (!bundle.Changes)
                return bundle.Result;

            facts.AccentSelection = accents;
            Apply(facts, bundle.Speakers);
            Apply(facts, bundle.Fallbacks);
            var filledFallbackKeys = bundle.Fallbacks.Filled
                .Select(entry => entry.Role.RoleKey)
                .ToHashSet(StringComparer.Ordinal);
            foreach (CastRole row in bundle.FallbackRows)
            {
                if (!filledFallbackKeys.Contains(row.RoleKey)
                    && facts.Assignments.TryGetValue(row.RoleKey, out CastAssignment? held)
                    && held.Provenance == VoiceProvenance.Automatic)
                    facts.Assignments.Remove(row.RoleKey);
            }
            facts.CastRound++;
            return bundle.Result;
        });
    }

    /// <summary>
    /// The plan the next press would apply, planned for the next round, without changing anything:
    /// no round, no assignments, no notes, no accent selection. Null when no analysis has run,
    /// because there is nothing to plan from. <see cref="RandomizeOffer.Changes"/> is false when the
    /// resulting assignments equal the ones the book holds, so the screen can disable a press that
    /// could not change the cast.
    /// </summary>
    public RandomizeOffer? PreviewRandomize(AccentSelection accents)
    {
        return _state.Read<RandomizeOffer?>(facts =>
        {
            if (facts.Analysis is null)
                return null;
            RandomizeBundle bundle = BuildRandomizeCore(facts, accents);
            return new RandomizeOffer(bundle.Result, bundle.Changes);
        });
    }

    /// <summary>
    /// Plans the next round over a projection of the cast. Speaking candidates are the roles that
    /// are not fallback rows and hold no manual choice. A multilingual or banned voice is never
    /// chosen for a speaker or a fallback row. The projection omits every automatic
    /// fallback-row assignment, so an unneeded reservation is released before the speakers plan,
    /// while a manual fallback choice stays reserved. A fallback row joins the pass only when a
    /// projected speaking assignment names a provider that requires fallback voices. Changes means
    /// the resulting map differs from the book's own, by key set or by assignment value; notes never
    /// count as a change.
    /// </summary>
    private RandomizeBundle BuildRandomizeCore(BookFacts facts, AccentSelection accents)
    {
        AnalysisResult analysis = RequireAnalysisForCasting(facts, nameof(accents));
        int round = facts.CastRound + 1;
        IReadOnlyList<CastRole> roles = CastRolesCore(facts, analysis);
        CastRole[] fallbackRows = [.. roles.Where(VoiceAssignability.IsFallbackRole)];
        List<CastRole> candidates = CandidateRolesCore(facts, analysis);

        var projected = assignmentsSnapshot(facts);
        foreach (CastRole row in fallbackRows)
        {
            if (projected.TryGetValue(row.RoleKey, out CastAssignment? held)
                && held.Provenance == VoiceProvenance.Automatic)
                projected.Remove(row.RoleKey);
        }

        AutomaticCasting.CastingPlan speakers = AutomaticCasting.Plan(
            analysis, candidates, projected, facts.Catalog, accents, round, _excludedVoices());
        Project(projected, speakers);

        bool fallbackRequired = roles
            .Where(role => !VoiceAssignability.IsFallbackRole(role))
            .Any(role => projected.TryGetValue(role.RoleKey, out CastAssignment? assignment)
                && ProviderPolicy.RequiresFallbackVoices(_providers.Description(assignment.Voice.Provider)));
        CastRole[] rowsToPlan = fallbackRequired
            ? [.. fallbackRows.Where(row => !projected.ContainsKey(row.RoleKey))]
            : [];
        AutomaticCasting.CastingPlan fallbacks = AutomaticCasting.PlanFallbacks(
            rowsToPlan, projected, facts.Catalog, round, _providers, _excludedVoices());
        Project(projected, fallbacks);

        return new RandomizeBundle(
            ResultOf(speakers, fallbacks),
            !SameAssignments(facts.Assignments, projected),
            speakers,
            fallbacks,
            fallbackRows);
    }

    /// <summary>Writes a plan's outcome into a projected assignment map, so the next plan and the
    /// change check see the state the press would leave.</summary>
    private static void Project(Dictionary<string, CastAssignment> projected, AutomaticCasting.CastingPlan plan)
    {
        foreach ((CastRole role, VoiceReference voice) in plan.Filled)
            projected[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Automatic);
        foreach (AutoCastBlock block in plan.Blocked)
            projected.Remove(block.Role.RoleKey);
    }

    private static AutoCastResult ResultOf(AutomaticCasting.CastingPlan speakers, AutomaticCasting.CastingPlan fallbacks) =>
        new(
            speakers.Filled.Count + fallbacks.Filled.Count,
            speakers.Blocked.Count + fallbacks.Blocked.Count,
            [.. speakers.Filled.Select(entry => entry.Role), .. fallbacks.Filled.Select(entry => entry.Role)],
            [.. speakers.Blocked, .. fallbacks.Blocked]);

    private static bool SameAssignments(
        Dictionary<string, CastAssignment> current, Dictionary<string, CastAssignment> planned)
    {
        if (current.Count != planned.Count)
            return false;
        foreach ((string roleKey, CastAssignment assignment) in current)
        {
            if (!planned.TryGetValue(roleKey, out CastAssignment? other) || other != assignment)
                return false;
        }
        return true;
    }

    /// <summary>
    /// One planned press before anything is written: the speaker plan, the fallback-row plan, the
    /// fallback rows the press owns, the combined result the caller reports, and whether applying
    /// it would change the cast.
    /// </summary>
    private sealed record RandomizeBundle(
        AutoCastResult Result,
        bool Changes,
        AutomaticCasting.CastingPlan Speakers,
        AutomaticCasting.CastingPlan Fallbacks,
        IReadOnlyList<CastRole> FallbackRows);
}
