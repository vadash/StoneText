using System.Text;
using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The deterministic casting engine: per-character eligible voice pools and the round-aware
/// allocation that fills each character. The engine plans only — <see cref="BookWorkflow"/> is the
/// single public seam and applies the plan to its assignments. The four static roles are never
/// candidates and their voices are reserved: no automatic pass may place a reserved voice on a
/// character. Characters are served by descending dialogue-passage count through a maximum
/// bipartite matching, so a character takes a distinct unused eligible voice whenever a complete
/// distinct assignment exists; a character left unmatched takes the least-used eligible voice, so
/// a repeated voice begins only once the unused ones are exhausted. A carried automatic voice is a
/// hint: its character ranks it first and reuses it, while a hint another character already holds
/// yields to that holder. Eligible pools are built once per casting preference and shared by every
/// candidate with that preference. The same round over the same inputs yields the same plan: no
/// randomness and no dependence on dictionary order. The round is one of the plan's inputs, so a
/// new round reshuffles the pools while a repeat of the recorded round reproduces the cast
/// exactly.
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
    /// Plans one automatic pass over the character candidates. The eligible pools are built once
    /// per casting preference the candidates use (unrestricted, male, female): the catalog narrowed
    /// by the accent selection and that preference, minus the multilingual voices, the banned
    /// voices, the reserved voices the static and fallback rows hold, and every voice whose
    /// provider the caller excluded. An excluded provider leaves no voice in any pool, so a plan
    /// over an exclusion fills only from the providers left. Every candidate with a preference
    /// shares one pool instance. A voice another character holds stays eligible: a
    /// character may repeat an already-used voice once the unused ones are exhausted.
    ///
    /// Each candidate's ranked voice order is built once, after the pools: its pool in round rank,
    /// then provider, then voice id, with its carried hint first. The order depends only on the
    /// pool, the role, the round, and the hint, so both phases read the same precomputed list
    /// instead of re-ranking on every matching step, and neither phase mutates it.
    ///
    /// Phase A is a priority-ordered maximum matching: candidates in descending dialogue-passage
    /// count, then identity, then role key; each candidate's voices in round rank, then provider,
    /// then voice id, with its carried hint first. Kuhn's augmenting paths match as many characters
    /// as possible to voices no non-candidate role holds. A candidate never displaces the holder of
    /// its own hint: it skips that voice and takes its next ranked voice instead. A carried hint
    /// stays with its holder when the later candidate has another eligible voice to take, because
    /// a carried row yields its voice only to a higher-priority row that already holds it or to a
    /// row the hint alone can serve. Phase B gives every unmatched candidate its carried hint when
    /// the eligible pool holds it; otherwise the eligible voice with the lowest usage count, where
    /// the counts start from the non-candidate holders and include the phase-A matches, and ties
    /// break by round rank, provider, and voice id. A carried hint outside the candidate's pool
    /// falls back to those ordinary rules. Only a candidate whose eligible pool is empty blocks,
    /// because every other candidate can reuse a voice. A null catalog blocks every candidate,
    /// because without a catalog there is nothing to offer.
    internal static CastingPlan Plan(
        AnalysisResult analysis,
        IReadOnlyList<CastRole> candidates,
        IReadOnlyDictionary<string, CastAssignment> assignments,
        TtsCatalogResult? catalog,
        AccentSelection accents,
        int round,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved,
        IReadOnlyDictionary<string, VoiceReference> carriedHints,
        IReadOnlySet<string>? excludedProviders = null)
    {
        var filled = new List<(CastRole, VoiceReference)>();
        var blocked = new List<AutoCastBlock>();
        List<CastRole> ordered = [.. Ordered(analysis, candidates)];

        if (catalog is null)
        {
            foreach (CastRole role in ordered)
            {
                blocked.Add(new AutoCastBlock(
                    role,
                    HeldVoice(assignments, role),
                    "No voice catalog: randomizing needs the voice list before it can choose.",
                    ["Refresh the voice catalog."]));
            }
            return new CastingPlan(filled, blocked);
        }

        var candidateKeys = ordered.Select(role => role.RoleKey).ToHashSet(StringComparer.Ordinal);
        var usage = new Dictionary<VoiceReference, int>();
        var heldByNonCandidate = new HashSet<VoiceReference>();
        foreach ((string roleKey, CastAssignment assignment) in assignments)
        {
            if (candidateKeys.Contains(roleKey))
                continue;
            heldByNonCandidate.Add(assignment.Voice);
            usage[assignment.Voice] = usage.GetValueOrDefault(assignment.Voice) + 1;
        }

        HashSet<string> excluded = ExcludedProviderSet(excludedProviders);
        Dictionary<CastingPreference, List<VoiceReference>> sharedPools =
            SharedPools(catalog, ordered, accents, banned, reserved, excluded);
        List<VoiceReference>[] pools =
            [.. ordered.Select(role => sharedPools[role.Preference ?? CastingPreference.Unrestricted])];
        VoiceReference?[] hints =
            [.. ordered.Select(role =>
                carriedHints.TryGetValue(role.RoleKey, out VoiceReference? carried) ? carried : null)];
        List<VoiceReference>[] ranked =
            [.. ordered.Select((role, index) => Ranked(pools[index], role, round, hints[index]))];
        VoiceReference?[] matched = new VoiceReference?[ordered.Count];
        var owner = new Dictionary<VoiceReference, int>();
        for (int index = 0; index < ordered.Count; index++)
        {
            if (matched[index] is null)
            {
                TryMatch(index, ranked, hints, heldByNonCandidate, owner, matched, []);
            }
        }

        for (int index = 0; index < ordered.Count; index++)
        {
            CastRole role = ordered[index];
            if (matched[index] is { } voice)
            {
                filled.Add((role, voice));
                usage[voice] = usage.GetValueOrDefault(voice) + 1;
                continue;
            }
            if (pools[index].Count == 0)
            {
                blocked.Add(new AutoCastBlock(
                    role,
                    HeldVoice(assignments, role),
                    $"No eligible voice for {role.DisplayName}: the accent selection, the {PreferenceName(role.Preference)} casting preference, the multilingual and banned voices, and the reserved static-role voices leave no voice.",
                    ["Broaden the accent selection.", "Change the casting preference.", "Change a manual voice reservation."]));
                continue;
            }

            VoiceReference? hint = hints[index];
            VoiceReference chosen = hint is not null && pools[index].Contains(hint)
                ? hint
                : LeastUsed(ranked[index], usage);
            filled.Add((role, chosen));
            usage[chosen] = usage.GetValueOrDefault(chosen) + 1;
        }

        return new CastingPlan(filled, blocked);
    }

    /// <summary>
    /// Kuhn's one augmenting-path attempt for the candidate at this index. The voice list is the
    /// candidate's precomputed rank order: its pool minus every voice a non-candidate role holds,
    /// in round rank order with the candidate's carried hint first. The per-attempt visited set
    /// keeps one attempt from looping. Recursing into a voice's current owner lets a later candidate
    /// displace an earlier match when that owner has another voice to fall back into. Two voices
    /// are never displaced: the candidate's own hint, which its hint holder keeps, and another
    /// candidate's carried hint when this candidate has another eligible voice to take, because a
    /// carried row yields its voice only to a higher-priority row that already holds it or to a
    /// row with no other eligible voice. A candidate that can take nothing distinct goes unmatched
    /// into phase B.
    /// </summary>
    private static bool TryMatch(
        int index,
        IReadOnlyList<List<VoiceReference>> ranked,
        IReadOnlyList<VoiceReference?> hints,
        IReadOnlySet<VoiceReference> heldByNonCandidate,
        Dictionary<VoiceReference, int> owner,
        VoiceReference?[] matched,
        HashSet<VoiceReference> visited)
    {
        VoiceReference? hint = hints[index];
        foreach (VoiceReference voice in ranked[index])
        {
            if (heldByNonCandidate.Contains(voice) || !visited.Add(voice))
                continue;
            if (owner.TryGetValue(voice, out int other))
            {
                if (voice == hint
                    || (hints[other] == voice && HasAnotherEligibleVoice(ranked[index], voice, heldByNonCandidate))
                    || !TryMatch(other, ranked, hints, heldByNonCandidate, owner, matched, visited))
                {
                    continue;
                }
            }
            owner[voice] = index;
            matched[index] = voice;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the ranked list holds a voice the attempt could still take: anything but the voice
    /// under test that no non-candidate role holds. Anything an owner holds stays reachable,
    /// because the path may still move that owner, so only non-candidate holders rule a voice out.
    /// </summary>
    private static bool HasAnotherEligibleVoice(
        IReadOnlyList<VoiceReference> ranked,
        VoiceReference voice,
        IReadOnlySet<VoiceReference> heldByNonCandidate)
    {
        foreach (VoiceReference candidate in ranked)
        {
            if (candidate != voice && !heldByNonCandidate.Contains(candidate))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The candidates in the fixed processing order: descending dialogue-passage count, then the
    /// character's stable identity rank, then the role key. A non-character role is never looked up
    /// in the analysis rows.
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

    /// The picker's eligibility truth from the planner's own code path: the per-preference
    /// eligible pools a plan would build over these inputs, keyed by casting preference. Each
    /// pool is built by the same filter the plan reads, so the picker marks from this offer
    /// instead of rebuilding the accent, preference, multilingual, ban, and reservation filters.
    /// The picker passes no exclusion, so excluded providers stay listed while a plan with an
    /// exclusion filters them. A null catalog offers nothing, because a plan over nothing fills
    /// nothing.
    internal static IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> Offer(
        TtsCatalogResult? catalog,
        AccentSelection accents,
        IReadOnlySet<VoiceReference> banned,
        IReadOnlySet<VoiceReference> reserved,
        IReadOnlySet<string>? excludedProviders = null)
    {
        if (catalog is null)
            return new Dictionary<CastingPreference, IReadOnlyList<VoiceReference>>();
        HashSet<string> excluded = ExcludedProviderSet(excludedProviders);
        return new Dictionary<CastingPreference, IReadOnlyList<VoiceReference>>
        {
            [CastingPreference.Unrestricted] = EligibleVoices(
                catalog,
                CastingPreference.Unrestricted,
                accents,
                banned,
                reserved,
                excluded),
            [CastingPreference.Male] = EligibleVoices(
                catalog,
                CastingPreference.Male,
                accents,
                banned,
                reserved,
                excluded),
            [CastingPreference.Female] = EligibleVoices(
                catalog,
                CastingPreference.Female,
                accents,
                banned,
                reserved,
                excluded),
        };
    }

    /// The eligible pools, one per preference the candidates use: unrestricted (including a null
    /// preference), male, and female. Every candidate with a preference shares its one list
    /// instance, so the catalog is scanned at most three times and nothing mutates a pool.
    private static Dictionary<CastingPreference, List<VoiceReference>> SharedPools(
        TtsCatalogResult catalog, IReadOnlyList<CastRole> ordered, AccentSelection accents,
        IReadOnlySet<VoiceReference> banned, IReadOnlySet<VoiceReference> reserved,
        HashSet<string> excludedProviders)
    {
        var pools = new Dictionary<CastingPreference, List<VoiceReference>>();
        foreach (CastRole role in ordered)
        {
            CastingPreference preference = role.Preference ?? CastingPreference.Unrestricted;
            if (!pools.ContainsKey(preference))
                pools[preference] = EligibleVoices(catalog, preference, accents, banned, reserved, excludedProviders);
        }
        return pools;
    }

    /// The provider ids automatic casting skips, matched without regard to case because screen
    /// labels and provider ids do not share casing. Null or empty means no provider is skipped,
    /// which is the plan the picker and every existing caller already read.
    private static HashSet<string> ExcludedProviderSet(IReadOnlySet<string>? excludedProviders) =>
        excludedProviders is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(excludedProviders, StringComparer.OrdinalIgnoreCase);

    /// One shared eligible pool: the accent selection, narrowed by the casting preference
    /// (metadata-unknown gender only serves unrestricted roles), minus the multilingual, banned,
    /// reserved, and excluded-provider voices. Unavailability never narrows the pool because it
    /// surfaces through the readiness gate instead, and a voice another character holds stays
    /// eligible.
    private static List<VoiceReference> EligibleVoices(
        TtsCatalogResult catalog, CastingPreference preference, AccentSelection accents,
        IReadOnlySet<VoiceReference> banned, IReadOnlySet<VoiceReference> reserved,
        HashSet<string> excludedProviders)
    {
        return catalog.Records
            .Where(record => accents.Allows(record.Accent))
            .Where(record => GenderMatches(record.Gender, preference))
            .Where(record => !record.Multilingual)
            .Where(record => !banned.Contains(record.Reference))
            .Where(record => !reserved.Contains(record.Reference))
            .Where(record => !excludedProviders.Contains(record.Reference.Provider))
            .Select(record => record.Reference)
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// The pool's voices in this round's order: ascending round rank, then provider and voice id as
    /// the collision tie-break, with the candidate's carried hint first when the pool offers it.
    /// The rank is stable FNV-1a over the round, the role, the provider, and the voice id, so
    /// nothing here depends on enumeration order. The result depends only on the pool, the role,
    /// the round, and the hint, so the plan builds it once per candidate and both phases read it.
    /// </summary>
    private static List<VoiceReference> Ranked(
        IReadOnlyCollection<VoiceReference> pool, CastRole role, int round, VoiceReference? hint)
    {
        IEnumerable<VoiceReference> ranked = pool
            .Where(voice => voice != hint)
            .Select(voice => (Voice: voice, Rank: RoundRank(round, role, voice)))
            .OrderBy(candidate => candidate.Rank)
            .ThenBy(candidate => candidate.Voice.Provider, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Voice.VoiceId, StringComparer.Ordinal)
            .Select(candidate => candidate.Voice);
        return hint is not null && pool.Contains(hint) ? [hint, .. ranked] : [.. ranked];
    }

    /// <summary>
    /// The eligible voice with the lowest usage count, so a repeated voice spreads across the
    /// least-used candidates first; ties break by round rank, provider, and voice id, which is the
    /// order the candidate's precomputed rank list already carries.
    /// </summary>
    private static VoiceReference LeastUsed(
        List<VoiceReference> ranked, IReadOnlyDictionary<VoiceReference, int> usage)
    {
        VoiceReference least = ranked[0];
        int leastCount = usage.GetValueOrDefault(least);
        for (int index = 1; index < ranked.Count && leastCount > 0; index++)
        {
            int count = usage.GetValueOrDefault(ranked[index]);
            if (count < leastCount)
            {
                least = ranked[index];
                leastCount = count;
            }
        }
        return least;
    }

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

    internal static bool GenderMatches(VoiceGender gender, CastingPreference preference) => preference switch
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
