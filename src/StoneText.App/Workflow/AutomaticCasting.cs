using System.Text;
using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The deterministic casting engine: per-role eligible voice pools, the round-aware ranking that
/// picks one voice per role, and the fallback-row pool. The engine plans only —
/// <see cref="BookWorkflow"/> is the single public seam and applies the plan to its assignments.
/// The invariant is that every filled speaking role receives a voice no other speaking role holds,
/// and that the same round over the same inputs yields the same plan: no randomness and no
/// dependence on dictionary order. The round is one of the plan's inputs, so a new round reshuffles
/// the pools while a repeat of the recorded round reproduces the cast exactly.
/// </summary>
internal static class AutomaticCasting
{
    /// <summary>
    /// The plan for the roles it was asked about: the voice chosen for each filled role and the
    /// blocked outcomes for the roles no eligible voice could serve. Order carries the processing
    /// order, which is the deterministic order the workflow applies assignments in.
    /// </summary>
    internal sealed record CastingPlan(
        IReadOnlyList<(CastRole Role, VoiceReference Voice)> Filled,
        IReadOnlyList<AutoCastBlock> Blocked);

    /// <summary>
    /// Plans one automatic pass over the speaking roles. Candidates are filled in the fixed
    /// processing order — descending dialogue-passage count, then stable character identity or
    /// role key — each taking the best eligible voice against the assignments as they stand at its
    /// turn (the caller's projected state plus every earlier candidate's fresh choice). A voice any
    /// other role holds is never eligible, so one voice can never end up on two speaking roles.
    /// A multilingual voice and a banned voice are never eligible, because automatic casting
    /// speaks one language and the user banned the voice. Within the eligible pool the rank is a
    /// stable hash of the round, the role, and the voice, so a new round genuinely reshuffles
    /// while the same round reproduces the same plan; provider and voice id stay the collision
    /// tie-break. A null catalog blocks every candidate, because without a catalog there is
    /// nothing to offer. Empty eligible pools block visibly with the three remedies.
    /// </summary>
    internal static CastingPlan Plan(
        AnalysisResult analysis,
        IReadOnlyList<CastRole> candidates,
        IReadOnlyDictionary<string, CastAssignment> assignments,
        TtsCatalogResult? catalog,
        AccentSelection accents,
        int round,
        IReadOnlySet<VoiceReference> banned)
    {
        var filled = new List<(CastRole, VoiceReference)>();
        var blocked = new List<AutoCastBlock>();

        if (catalog is null)
        {
            foreach (CastRole role in Ordered(analysis, candidates))
            {
                blocked.Add(new AutoCastBlock(
                    role,
                    HeldVoice(assignments, role),
                    "No voice catalog: randomizing needs the voice list before it can choose.",
                    ["Refresh the voice catalog."]));
            }
            return new CastingPlan(filled, blocked);
        }

        // Every voice a role other than the candidate holds is out of the candidate's pool, and
        // each choice joins the held set before the next candidate is planned.
        var held = assignments.ToDictionary(pair => pair.Key, pair => pair.Value.Voice, StringComparer.Ordinal);
        foreach (CastRole role in Ordered(analysis, candidates))
        {
            List<VoiceReference> pool = EligibleVoices(catalog, role, accents, held, banned);
            if (pool.Count == 0)
            {
                blocked.Add(new AutoCastBlock(
                    role,
                    HeldVoice(assignments, role),
                    $"No unused voice for {role.DisplayName}: the accent selection, the {PreferenceName(role.Preference)} casting preference, the multilingual and banned voices, and the voices already in the cast leave no voice.",
                    ["Broaden the accent selection.", "Change the casting preference.", "Change a manual voice reservation."]));
                continue;
            }

            VoiceReference chosen = Best(pool, role, round);
            filled.Add((role, chosen));
            held[role.RoleKey] = chosen;
        }

        return new CastingPlan(filled, blocked);
    }

    /// <summary>
    /// Plans the fallback rows a pass must fill, in cast order. A fallback pool holds the catalog
    /// records whose gender is the row's gender, that are neither multilingual nor banned, and
    /// whose provider declares that its voices may serve as fallback voices. The accent selection
    /// does not apply, and no ordinary role's voice is excluded, because a reservation is never
    /// checked for distinctness against a speaking role. The second row leaves out the first row's
    /// fresh choice whenever that still leaves it a voice, so the two reservations differ when the
    /// pools allow it. A null catalog blocks every row named here, because a fallback voice must
    /// come from the catalog.
    /// </summary>
    internal static CastingPlan PlanFallbacks(
        IReadOnlyList<CastRole> rows,
        IReadOnlyDictionary<string, CastAssignment> assignments,
        TtsCatalogResult? catalog,
        int round,
        TtsProviderRegistry providers,
        IReadOnlySet<VoiceReference> banned)
    {
        var filled = new List<(CastRole, VoiceReference)>();
        var blocked = new List<AutoCastBlock>();

        if (catalog is null)
        {
            foreach (CastRole row in rows)
            {
                blocked.Add(new AutoCastBlock(
                    row,
                    HeldVoice(assignments, row),
                    $"No voice catalog: {row.DisplayName} needs the voice list before a fallback voice can be chosen.",
                    ["Refresh the voice catalog.", "Choose the fallback voice manually."]));
            }
            return new CastingPlan(filled, blocked);
        }

        var fresh = new List<VoiceReference>();
        foreach (CastRole row in rows)
        {
            VoiceGender gender = row.Kind == CastRoleKind.FallbackFemale ? VoiceGender.Female : VoiceGender.Male;
            List<VoiceReference> pool = catalog.Records
                .Where(record => record.Gender == gender)
                .Where(record => !record.Multilingual)
                .Where(record => !banned.Contains(record.Reference))
                .Where(record => ProviderPolicy.MayServeAsFallback(providers.Description(record.Reference.Provider)))
                .Select(record => record.Reference)
                .Distinct()
                .ToList();
            if (fresh.Count > 0)
            {
                List<VoiceReference> distinct = [.. pool.Where(voice => !fresh.Contains(voice))];
                if (distinct.Count > 0)
                    pool = distinct;
            }
            if (pool.Count == 0)
            {
                blocked.Add(new AutoCastBlock(
                    row,
                    HeldVoice(assignments, row),
                    $"No fallback voice for {row.DisplayName}: the multilingual and banned voices leave no fallback-capable {GenderName(gender)} voice.",
                    ["Refresh the voice catalog.", "Choose the fallback voice manually."]));
                continue;
            }

            VoiceReference chosen = Best(pool, row, round);
            filled.Add((row, chosen));
            fresh.Add(chosen);
        }

        return new CastingPlan(filled, blocked);
    }

    /// <summary>
    /// The candidates in the fixed processing order: descending dialogue-passage count, then the
    /// character's stable identity rank or, for a role with no analysis row, its role key, then the
    /// role key. A non-character role is never looked up in the analysis rows.
    /// </summary>
    private static IEnumerable<CastRole> Ordered(AnalysisResult analysis, IReadOnlyList<CastRole> candidates)
    {
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);
        return candidates
            .OrderByDescending(role => role.PassageCount)
            .ThenBy(
                role => role.Kind == CastRoleKind.Character
                    ? AnalysisResult.IdentityRank(rowsById[role.RoleKey]).ToString("D20")
                    : role.RoleKey,
                StringComparer.Ordinal)
            .ThenBy(role => role.RoleKey, StringComparer.Ordinal);
    }

    /// <summary>The eligible pool for one role: the accent selection, narrowed by the casting
    /// preference (metadata-unknown gender only serves unrestricted roles), minus the multilingual
    /// and banned voices, minus every voice another role already holds. Unavailability never
    /// narrows the pool because it surfaces through the readiness gate instead.</summary>
    private static List<VoiceReference> EligibleVoices(
        TtsCatalogResult catalog, CastRole role, AccentSelection accents,
        IReadOnlyDictionary<string, VoiceReference> held, IReadOnlySet<VoiceReference> banned)
    {
        CastingPreference preference = role.Preference ?? CastingPreference.Unrestricted;
        var heldElsewhere = held
            .Where(pair => !string.Equals(pair.Key, role.RoleKey, StringComparison.Ordinal))
            .Select(pair => pair.Value)
            .ToHashSet();
        return catalog.Records
            .Where(record => accents.Allows(record.Accent))
            .Where(record => GenderMatches(record.Gender, preference))
            .Where(record => !record.Multilingual)
            .Where(record => !banned.Contains(record.Reference))
            .Where(record => !heldElsewhere.Contains(record.Reference))
            .Select(record => record.Reference)
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// The pool's best voice for this round: ascending round rank, then provider and voice id as
    /// the collision tie-break. The rank is stable FNV-1a over the round, the role, the provider,
    /// and the voice id, so nothing here depends on enumeration order.
    /// </summary>
    private static VoiceReference Best(IReadOnlyCollection<VoiceReference> pool, CastRole role, int round) =>
        pool.Select(voice => (Voice: voice, Rank: RoundRank(round, role, voice)))
            .OrderBy(candidate => candidate.Rank)
            .ThenBy(candidate => candidate.Voice.Provider, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Voice.VoiceId, StringComparer.Ordinal)
            .First().Voice;

    private static ulong RoundRank(int round, CastRole role, VoiceReference voice)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        byte[] bytes = Encoding.UTF8.GetBytes($"{round}\u001f{role.RoleKey}\u001f{voice.Provider}\u001f{voice.VoiceId}");
        ulong hash = offsetBasis;
        foreach (byte value in bytes)
        {
            hash ^= value;
            hash *= prime;
        }
        return hash;
    }

    private static VoiceReference? HeldVoice(
        IReadOnlyDictionary<string, CastAssignment> assignments, CastRole role) =>
        assignments.TryGetValue(role.RoleKey, out CastAssignment? assignment) ? assignment.Voice : null;

    private static bool GenderMatches(VoiceGender gender, CastingPreference preference) => preference switch
    {
        CastingPreference.Male => gender == VoiceGender.Male,
        CastingPreference.Female => gender == VoiceGender.Female,
        _ => true,
    };

    private static string GenderName(VoiceGender gender) => gender == VoiceGender.Male ? "male" : "female";

    private static string PreferenceName(CastingPreference? preference) => preference switch
    {
        CastingPreference.Male => "Male",
        CastingPreference.Female => "Female",
        CastingPreference.Unrestricted => "Unrestricted",
        _ => "Unrestricted",
    };
}
