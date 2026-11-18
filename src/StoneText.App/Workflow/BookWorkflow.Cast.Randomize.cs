using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>Randomize: the recorded cast round, its offer, and the plan one press applies.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Opens one cast round and applies that round's plan under the screen's choices. The plan
    /// covers every character without a manual choice and nothing else: the narrator, both
    /// fallback rows, and the unknown speaker are chosen by hand, and a voice any of them holds is
    /// reserved against automatic casting. The press is refused unless all four static rows hold a
    /// manual voice, and the refusal names the missing rows. A multilingual or banned voice is
    /// never chosen, and neither is a voice from a provider the choices exclude, while a manual
    /// choice of one stays. Manual choices are never moved.
    /// A pass that would change nothing returns its plan and writes nothing: no round, no accent
    /// selection, no notes. Otherwise the accent selection is recorded, the plan is applied, and
    /// the round advances, so the same round over the same inputs reproduces the same cast while
    /// the next press genuinely changes the cast. The exclusion is the caller's per-pass input and
    /// is never persisted.
    /// Deterministic, never synthesizes, never starts a conversion. Throws when no analysis has run
    /// or a static role holds no manual voice.
    /// </summary>
    public AutoCastResult Randomize(CastingChoices choices)
    {
        _state.RequireUnlocked("Randomizing the cast");
        return _state.Update(facts =>
        {
            RequireStaticManualVoices(facts);
            RandomizeBundle bundle = BuildRandomizeCore(facts, choices);
            if (!bundle.Changes)
                return bundle.Result;

            facts.AccentSelection = choices.Accents;
            Apply(facts, bundle.Plan);
            facts.CastRound++;
            return bundle.Result;
        });
    }

    /// <summary>
    /// The plan the next press would apply, planned for the next round under the screen's choices,
    /// without changing anything: no round, no assignments, no notes, no accent selection. Null
    /// when no analysis has run, because the press is refused then. A provider the choices exclude
    /// is never offered, while a manual choice of one stays. <see cref="RandomizeOffer.Changes"/> is
    /// false when the resulting assignments equal the ones the book holds, so the screen can
    /// disable a press that could not change the cast.
    /// </summary>
    public RandomizeOffer? PreviewRandomize(CastingChoices choices)
    {
        return _state.Read<RandomizeOffer?>(facts =>
        {
            if (facts.Analysis is null)
                return null;
            if (MissingStaticManualVoices(facts, facts.Analysis).Count > 0)
                return null;
            RandomizeBundle bundle = BuildRandomizeCore(facts, choices);
            return new RandomizeOffer(bundle.Result, bundle.Changes);
        });
    }

    /// <summary>
    /// Plans the next round over the characters that hold no manual choice. The static roles and
    /// every manual character assignment stay in the projection, so their voices are reserved
    /// against the plan. Changes means the resulting map differs from the book's own, by key set or
    /// by assignment value; notes never count as a change.
    /// </summary>
    private static RandomizeBundle BuildRandomizeCore(BookFacts facts, CastingChoices choices)
    {
        AnalysisResult analysis = RequireAnalysisForCasting(facts, nameof(choices));
        int round = facts.CastRound + 1;
        List<CastRole> candidates = CandidateRolesCore(facts, analysis);
        var projected = assignmentsSnapshot(facts);
        IReadOnlySet<VoiceReference> reserved = StaticVoicesCore(facts, analysis);

        AutomaticCasting.CastingPlan plan = AutomaticCasting.Plan(
            analysis, candidates, projected, facts.Catalog,
            new CastingPass(
                choices.Accents,
                choices.Banned,
                choices.ExcludedProviders,
                round,
                CarriedHintsCore(facts),
                reserved));
        Project(projected, plan);

        return new RandomizeBundle(
            new AutoCastResult(
                plan.Filled.Count,
                plan.Blocked.Count,
                [.. plan.Filled.Select(entry => entry.Role)],
                plan.Blocked),
            !SameAssignments(facts.Assignments, projected),
            plan);
    }

    /// <summary>Writes a plan's outcome into a projected assignment map, so the change check sees
    /// the state the press would leave.</summary>
    private static void Project(Dictionary<string, CastAssignment> projected, AutomaticCasting.CastingPlan plan)
    {
        foreach ((CastRole role, VoiceReference voice) in plan.Filled)
            projected[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Automatic);
        foreach (AutoCastBlock block in plan.Blocked)
            projected.Remove(block.Role.RoleKey);
    }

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
    /// The voices every static role holds, which automatic casting may never place on a character:
    /// the narrator's, the unknown speaker's, and both fallback rows'.
    /// </summary>
    private static HashSet<VoiceReference> StaticVoicesCore(BookFacts facts, AnalysisResult analysis)
    {
        var voices = new HashSet<VoiceReference>();
        foreach (CastRole role in CastRolesCore(facts, analysis))
        {
            if (role.Kind == CastRoleKind.Character)
                continue;
            if (AssignmentOrNull(facts, role) is { } assignment)
                voices.Add(assignment.Voice);
        }
        return voices;
    }

    /// <summary>
    /// The gate R4 states: every static role must hold a manual voice before a pass may run. The
    /// message names exactly the missing rows, so the screen can state what to fix.
    /// </summary>
    private static void RequireStaticManualVoices(BookFacts facts)
    {
        AnalysisResult? analysis = facts.Analysis;
        if (analysis is null)
            return;
        IReadOnlyList<CastRole> missing = MissingStaticManualVoices(facts, analysis);
        if (missing.Count == 0)
            return;
        throw new ArgumentException(
            "Randomize needs a manual voice for every static role. Missing: "
            + string.Join(", ", missing.Select(role => role.DisplayName)) + ".");
    }

    private static IReadOnlyList<CastRole> MissingStaticManualVoices(BookFacts facts, AnalysisResult analysis) =>
        [.. CastRolesCore(facts, analysis)
            .Where(role => role.Kind != CastRoleKind.Character)
            .Where(role => AssignmentOrNull(facts, role) is not { Provenance: VoiceProvenance.Manual })];

    /// <summary>
    /// One planned press before anything is written: the character plan, the result the caller
    /// reports, and whether applying it would change the cast.
    /// </summary>
    private sealed record RandomizeBundle(
        AutoCastResult Result,
        bool Changes,
        AutomaticCasting.CastingPlan Plan);
}
