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
    /// Plans one automatic pass over the character candidates. The eligible pools are
    /// <see cref="CastingEligibility"/>'s answer for the pass, built once per casting preference
    /// the candidates use (unrestricted, male, female): the catalog narrowed by the accent
    /// selection and that preference, minus the multilingual voices, the banned voices, the
    /// reserved voices the caller passes, and every voice whose provider the pass excludes. An
    /// excluded provider leaves no voice in any pool, so a plan over an exclusion fills only from
    /// the providers left. Every candidate with a preference shares one pool instance. A voice
    /// another character holds stays eligible: a character may repeat an already-used voice once
    /// the unused ones are exhausted.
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
        CastingPass pass)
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

        CastingPreference[] preferences =
            [.. ordered.Select(role => role.Preference ?? CastingPreference.Unrestricted).Distinct()];
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> sharedPools =
            CastingEligibility.Pools(catalog, preferences, pass);
        IReadOnlyList<VoiceReference>[] pools =
            [.. ordered.Select(role => sharedPools[role.Preference ?? CastingPreference.Unrestricted])];
        VoiceReference?[] hints =
            [.. ordered.Select(role =>
                pass.CarriedHints.TryGetValue(role.RoleKey, out VoiceReference? carried) ? carried : null)];
        List<VoiceReference>[] ranked =
            [.. ordered.Select((role, index) => Ranked(pools[index], role, pass.Round, hints[index]))];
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
    /// eligible pools a plan would build over the same pass input and catalog, keyed by casting
    /// preference. Each pool is one <see cref="CastingEligibility"/> answer, so the picker marks
    /// from this offer instead of rebuilding the accent, preference, multilingual, ban, and
    /// reservation filters. The picker builds its pass with no excluded providers, so they stay
    /// listed while a plan with an exclusion filters them. A null catalog offers nothing, because
    /// a plan over nothing fills nothing.
    internal static IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> Offer(
        TtsCatalogResult? catalog,
        CastingPass pass) =>
        CastingEligibility.Pools(
            catalog,
            [CastingPreference.Unrestricted, CastingPreference.Male, CastingPreference.Female],
            pass);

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

    private static string PreferenceName(CastingPreference? preference) => preference switch
    {
        CastingPreference.Male => "Male",
        CastingPreference.Female => "Female",
        CastingPreference.Unrestricted => "Unrestricted",
        _ => "Unrestricted",
    };
}
