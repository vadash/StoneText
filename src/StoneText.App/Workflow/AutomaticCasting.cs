using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The deterministic automatic casting engine: per-character eligible voice pools and the
/// precedence that picks one voice per candidate role. The engine plans only —
/// <see cref="BookWorkflow"/> is the single public seam and applies the plan to its assignments.
/// The invariant is that every filled character receives a voice no other role holds, and that
/// identical inputs yield identical outputs: no randomness, no dependence on dictionary order.
/// </summary>
internal static class AutomaticCasting
{
    /// <summary>
    /// The plan for the candidate roles: the voice chosen for each filled role and the blocked
    /// outcomes for the roles no eligible voice could serve. Order carries the processing order,
    /// which is the deterministic order the workflow applies assignments in.
    /// </summary>
    internal sealed record CastingPlan(
        IReadOnlyList<(CastRole Role, VoiceReference Voice)> Filled,
        IReadOnlyList<AutoCastBlock> Blocked);

    /// <summary>
    /// Plans one automatic casting pass. Candidates are filled in the fixed processing order —
    /// descending dialogue-passage count, then stable character identity — each taking the
    /// best eligible voice against the assignments as they stand at its turn (the caller's
    /// current state plus every earlier candidate's fresh choice). A voice any other role holds is
    /// never eligible, so one voice can never end up on two roles; the exclusive choice is the
    /// whole point of the pass. A null catalog blocks every candidate: without a catalog there is
    /// nothing to offer. Empty eligible pools block visibly with the three remedies.
    /// </summary>
    internal static CastingPlan Plan(
        AnalysisResult analysis,
        IReadOnlyList<CastRole> candidates,
        IReadOnlyDictionary<string, CastAssignment> assignments,
        TtsCatalogResult? catalog,
        AccentSelection accents,
        IReadOnlyDictionary<string, VoiceReference> previousAutomaticChoices)
    {
        var filled = new List<(CastRole, VoiceReference)>();
        var blocked = new List<AutoCastBlock>();

        if (catalog is null)
        {
            foreach (CastRole role in Ordered(analysis, candidates))
            {
                blocked.Add(new AutoCastBlock(
                    role,
                    previousAutomaticChoices.TryGetValue(role.RoleKey, out VoiceReference? previousVoice) ? previousVoice : null,
                    "No voice catalog: automatic casting needs the voice list before it can choose.",
                    ["Refresh the voice catalog."]));
            }
            return new CastingPlan(filled, blocked);
        }

        // Every voice a role other than the candidate holds is out of the candidate's pool, and
        // each choice joins the held set before the next candidate is planned.
        var held = assignments.ToDictionary(pair => pair.Key, pair => pair.Value.Voice, StringComparer.Ordinal);
        foreach (CastRole role in Ordered(analysis, candidates))
        {
            List<VoiceReference> pool = EligibleVoices(catalog, role, accents, held);
            if (pool.Count == 0)
            {
                blocked.Add(new AutoCastBlock(
                    role,
                    previousAutomaticChoices.TryGetValue(role.RoleKey, out VoiceReference? previous) ? previous : null,
                    $"No unused voice for {role.DisplayName}: the accent filter, the {PreferenceName(role.Preference)} casting preference, and the voices already in the cast leave no voice.",
                    ["Broaden the accent filter.", "Change the casting preference.", "Change a manual voice reservation."]));
                continue;
            }

            // The ranking tuple, in tie-break order: the character's own previous automatic
            // choice first, so a repeat pass never reshuffles, then the stable provider-qualified
            // identity, which is what makes the outcome identical for identical inputs.
            VoiceReference chosen = pool
                .Select(voice => (
                    Voice: voice,
                    IsPrevious: previousAutomaticChoices.TryGetValue(role.RoleKey, out VoiceReference? seed) && seed == voice,
                    voice.Provider,
                    voice.VoiceId))
                .OrderBy(candidate => !candidate.IsPrevious)
                .ThenBy(candidate => candidate.Provider, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.VoiceId, StringComparer.Ordinal)
                .First().Voice;

            filled.Add((role, chosen));
            held[role.RoleKey] = chosen;
        }

        return new CastingPlan(filled, blocked);
    }

    /// <summary>The candidate characters in the fixed processing order: descending
    /// dialogue-passage count, then stable identity.</summary>
    private static IEnumerable<CastRole> Ordered(AnalysisResult analysis, IReadOnlyList<CastRole> candidates)
    {
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);
        return candidates
            .OrderByDescending(role => role.PassageCount)
            .ThenBy(role => AnalysisResult.IdentityRank(rowsById[role.RoleKey]))
            .ThenBy(role => role.RoleKey, StringComparer.Ordinal);
    }

    /// <summary>The eligible pool for one character: the accent selection, narrowed by the
    /// casting preference (metadata-unknown gender only serves unrestricted roles), minus every
    /// voice another role already holds. Unavailability never narrows the pool — it surfaces
    /// through the readiness gate instead.</summary>
    private static List<VoiceReference> EligibleVoices(
        TtsCatalogResult catalog, CastRole role, AccentSelection accents,
        IReadOnlyDictionary<string, VoiceReference> held)
    {
        CastingPreference preference = role.Preference ?? CastingPreference.Unrestricted;
        var heldElsewhere = held
            .Where(pair => !string.Equals(pair.Key, role.RoleKey, StringComparison.Ordinal))
            .Select(pair => pair.Value)
            .ToHashSet();
        return catalog.Records
            .Where(record => AccentMatches(record.Accent, accents))
            .Where(record => GenderMatches(record.Gender, preference))
            .Where(record => !heldElsewhere.Contains(record.Reference))
            .Select(record => record.Reference)
            .Distinct()
            .ToList();
    }

    private static bool AccentMatches(VoiceAccent accent, AccentSelection accents) => accent switch
    {
        VoiceAccent.Us => accents.Us,
        VoiceAccent.Uk => accents.Uk,
        _ => accents.Other,
    };

    private static bool GenderMatches(VoiceGender gender, CastingPreference preference) => preference switch
    {
        CastingPreference.Male => gender == VoiceGender.Male,
        CastingPreference.Female => gender == VoiceGender.Female,
        _ => true,
    };

    private static string PreferenceName(CastingPreference? preference) => preference switch
    {
        CastingPreference.Male => "Male",
        CastingPreference.Female => "Female",
        CastingPreference.Unrestricted => "Unrestricted",
        _ => "Unrestricted",
    };
}
