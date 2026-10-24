using StoneText.App.Analysis;
using StoneText.App.Edge;

namespace StoneText.App.Workflow;

/// <summary>
/// The deterministic automatic casting engine: a proximity graph over the book's ordered
/// dialogue passages, per-character eligible voice pools, and the fixed five-step precedence
/// that picks one voice per candidate role. The engine plans only — <see cref="BookWorkflow"/>
/// is the single public seam and applies the plan to its assignments. Every step is
/// deterministic: no randomness anywhere, and identical inputs yield identical outputs.
/// </summary>
internal static class AutomaticCasting
{
    /// <summary>Turn distance between two dialogue passages and the proximity weight it adds:
    /// one turn apart weighs 3, two turns 2, three turns 1; anything farther weighs nothing.</summary>
    private static readonly int[] TurnWeights = [3, 2, 1];

    /// <summary>
    /// The plan for the candidate roles: the voice chosen for each filled role and the blocked
    /// outcomes for the roles no eligible voice could serve. Order carries the processing order,
    /// which is the deterministic order the workflow applies assignments in.
    /// </summary>
    internal sealed record CastingPlan(
        IReadOnlyList<(CastRole Role, VoiceReference Voice)> Filled,
        IReadOnlyList<AutoCastBlock> Blocked);

    /// <summary>
    /// Builds the character proximity graph from the analysis's ordered dialogue passages:
    /// a pair of attributed passages one dialogue turn apart adds weight 3 to their unordered
    /// pair, two turns adds 2, three turns adds 1, summed over all qualifying pairs. Unknown
    /// passages occupy dialogue turns but are never nodes; narration occupies no turn and does
    /// not reset proximity; no edges cross chapter boundaries and no character gains a self-edge.
    /// </summary>
    internal static IReadOnlyDictionary<(string, string), int> BuildProximityGraph(AnalysisResult analysis)
    {
        var weights = new Dictionary<(string, string), int>();
        IReadOnlyList<DialoguePassage> passages = analysis.DialoguePassages();
        for (int i = 0; i < passages.Count; i++)
        {
            for (int turn = 1; turn <= TurnWeights.Length; turn++)
            {
                int j = i + turn;
                if (j >= passages.Count || passages[j].Span.SpineIndex != passages[i].Span.SpineIndex)
                    continue;
                string? first = passages[i].CharacterId;
                string? second = passages[j].CharacterId;
                if (first is null || second is null || first == second)
                    continue;
                var key = string.CompareOrdinal(first, second) < 0 ? (first, second) : (second, first);
                weights[key] = weights.TryGetValue(key, out int current) ? current + TurnWeights[turn - 1] : TurnWeights[turn - 1];
            }
        }
        return weights;
    }

    /// <summary>
    /// Plans one automatic casting pass. Candidates are filled in the fixed processing order —
    /// descending total proximity weight, descending dialogue-passage count, then stable
    /// character identity (IdentityRank ascending, then character id ordinal) — each taking the
    /// best eligible voice by the five-step precedence against the assignments as they stand at
    /// its turn (the caller's current state plus every earlier candidate's fresh choice).
    /// A null catalog blocks every candidate: without a catalog there is nothing verified to
    /// offer. Empty eligible pools block visibly with the three remedies.
    /// </summary>
    internal static CastingPlan Plan(
        AnalysisResult analysis,
        IReadOnlyList<CastRole> candidates,
        IReadOnlyDictionary<string, CastAssignment> assignments,
        EdgeCatalogResult? catalog,
        AccentSelection accents,
        IReadOnlyDictionary<string, VoiceReference> previousAutomaticChoices)
    {
        IReadOnlyDictionary<(string, string), int> weights = BuildProximityGraph(analysis);
        // Voice usage counts every current assignment: manual, automatic, narrator, unknown
        // speaker — including the earlier candidates' choices made during this very pass.
        var usage = assignments.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);
        var manualVoices = assignments.Values
            .Where(assignment => assignment.Provenance == VoiceProvenance.Manual)
            .Select(assignment => assignment.Voice)
            .ToHashSet();

        var filled = new List<(CastRole, VoiceReference)>();
        var blocked = new List<AutoCastBlock>();

        if (catalog is null)
        {
            foreach (CastRole role in Ordered(analysis, candidates, weights))
            {
                blocked.Add(new AutoCastBlock(
                    role, previousAutomaticChoices.TryGetValue(role.RoleKey, out VoiceReference? held) ? held : null,
                    "No voice catalog: automatic casting needs the voice list before it can choose.",
                    ["Refresh the voice catalog."]));
            }
            return new CastingPlan(filled, blocked);
        }

        var neighbors = NeighborMap(analysis.Characters.Select(row => row.CharacterId), weights);
        foreach (CastRole role in Ordered(analysis, candidates, weights))
        {
            List<VoiceReference> pool = EligibleVoices(catalog, role, accents, manualVoices);
            // The role's own previous automatic choice never blocks its re-selection: the
            // candidate's own holding is excluded from usage so step 2 can still reach it.
            usage.Remove(role.RoleKey);
            if (pool.Count == 0)
            {
                blocked.Add(new AutoCastBlock(
                    role,
                    previousAutomaticChoices.TryGetValue(role.RoleKey, out VoiceReference? previous) ? previous : null,
                    $"No eligible voice for {role.DisplayName}: the accent filter, the {PreferenceName(role.Preference)} casting preference, and the reserved voices leave no voice.",
                    ["Broaden the accent filter.", "Change the casting preference.", "Change a manual voice reservation."]));
                continue;
            }

            VoiceReference chosen = pool
                .Select(voice => (
                    Voice: voice,
                    // Step 1: the added weighted collision cost against already-assigned neighbors.
                    Cost: Cost(role, voice, neighbors, weights, usage),
                    // Step 2: an unused voice — no other role currently holds it.
                    UsedByOther: usage.Values.Any(assignment => assignment.Voice == voice),
                    // Step 3: the character's existing eligible automatic choice is preserved
                    // among equally good candidates.
                    IsPrevious: previousAutomaticChoices.TryGetValue(role.RoleKey, out VoiceReference? seed) && seed == voice,
                    // Step 4: least-used eligible voice.
                    Usage: usage.Values.Count(assignment => assignment.Voice == voice),
                    // Step 5: stable provider-qualified voice identity.
                    voice.Provider,
                    voice.VoiceId))
                .OrderBy(candidate => candidate.Cost)
                .ThenBy(candidate => candidate.UsedByOther)
                .ThenBy(candidate => !candidate.IsPrevious)
                .ThenBy(candidate => candidate.Usage)
                .ThenBy(candidate => candidate.Provider, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.VoiceId, StringComparer.Ordinal)
                .First().Voice;

            filled.Add((role, chosen));
            usage[role.RoleKey] = new CastAssignment(chosen, VoiceProvenance.Automatic);
        }

        return new CastingPlan(filled, blocked);
    }

    /// <summary>The candidate characters in the fixed processing order: descending total
    /// proximity weight, descending dialogue-passage count, then stable identity.</summary>
    private static IEnumerable<CastRole> Ordered(
        AnalysisResult analysis, IReadOnlyList<CastRole> candidates,
        IReadOnlyDictionary<(string, string), int> weights)
    {
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);
        return candidates
            .Select(role => (
                Role: role,
                Weight: weights.Where(pair => pair.Key.Item1 == role.RoleKey || pair.Key.Item2 == role.RoleKey)
                    .Sum(pair => pair.Value)))
            .OrderByDescending(entry => entry.Weight)
            .ThenByDescending(entry => entry.Role.PassageCount)
            .ThenBy(entry => AnalysisResult.IdentityRank(rowsById[entry.Role.RoleKey]))
            .ThenBy(entry => entry.Role.RoleKey, StringComparer.Ordinal)
            .Select(entry => entry.Role);
    }

    /// <summary>The graph neighbors of every character id.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> NeighborMap(
        IEnumerable<string> characterIds, IReadOnlyDictionary<(string, string), int> weights)
    {
        var neighbors = characterIds.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        foreach ((string first, string second) in weights.Keys)
        {
            neighbors[first].Add(second);
            neighbors[second].Add(first);
        }
        return neighbors.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal);
    }

    /// <summary>Step 1's cost of giving the role this voice: the summed proximity weight of the
    /// role's edges to already-assigned neighbors whose current assignment holds the voice.</summary>
    private static int Cost(
        CastRole role, VoiceReference voice,
        IReadOnlyDictionary<string, IReadOnlyList<string>> neighbors,
        IReadOnlyDictionary<(string, string), int> weights,
        IReadOnlyDictionary<string, CastAssignment> usage)
    {
        int cost = 0;
        foreach (string neighborId in neighbors[role.RoleKey])
        {
            if (!usage.TryGetValue(neighborId, out CastAssignment? assignment) || assignment.Voice != voice)
                continue;
            var key = string.CompareOrdinal(role.RoleKey, neighborId) < 0
                ? (role.RoleKey, neighborId)
                : (neighborId, role.RoleKey);
            cost += weights[key];
        }
        return cost;
    }

    /// <summary>The eligible pool for one character: the accent selection, narrowed by the
    /// casting preference (metadata-unknown gender only serves unrestricted roles), minus every
    /// user-reserved voice. Unavailability never narrows the pool — it surfaces through the
    /// readiness gate instead.</summary>
    private static List<VoiceReference> EligibleVoices(
        EdgeCatalogResult catalog, CastRole role, AccentSelection accents, IReadOnlySet<VoiceReference> manualVoices)
    {
        CastingPreference preference = role.Preference ?? CastingPreference.Unrestricted;
        return catalog.Records
            .Where(record => AccentMatches(record.Accent, accents))
            .Where(record => GenderMatches(record.Gender, preference))
            .Where(record => !manualVoices.Contains(record.Reference))
            .Select(record => record.Reference)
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
