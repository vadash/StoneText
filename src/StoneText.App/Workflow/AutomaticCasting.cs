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
/// distinct assignment exists; a character left unmatched reuses the eligible voice whose
/// current holders it least co-occurs with — then the least-used — so a repeated voice begins
/// only once the unused ones are exhausted and never lands on a scene partner while an outside
/// voice remains. A carried automatic voice is a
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
    /// count, then identity, then role key; each candidate's voices in age tier, then round rank,
    /// then provider, then voice id, with its carried hint first. Kuhn's augmenting paths match as many characters
    /// as possible to voices no non-candidate role holds. A candidate never displaces the holder of
    /// its own hint: it skips that voice and takes its next ranked voice instead. A carried hint
    /// stays with its holder when the later candidate has another eligible voice to take, because
    /// a carried row yields its voice only to a higher-priority row that already holds it or to a
    /// row the hint alone can serve. Phase B gives every unmatched candidate its carried hint when
    /// the eligible pool holds it; otherwise the eligible voice minimizing co-occurrence with the
    /// characters holding it (dialogue turns within five passages in the same chapter), then age
    /// tier, then the lowest usage count, where the counts start from the non-candidate holders
    /// and include the phase-A matches, and ties break by round rank, provider, and voice id. A
    /// carried hint outside the candidate's pool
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

        var ages = new Dictionary<VoiceReference, VoiceAge>();
        foreach (VoiceCatalogRecord record in catalog.Records)
            ages.TryAdd(record.Reference, record.Age);
        var sharedPools = new Dictionary<(CastingPreference Preference, bool IsChild), IReadOnlyList<VoiceReference>>();
        foreach ((CastingPreference preference, bool isChild) in ordered
            .Select(role => (
                role.Preference ?? CastingPreference.Unrestricted,
                role.Age == VoiceAge.Child))
            .Distinct())
        {
            sharedPools[(preference, isChild)] = CastingEligibility.PoolsForAge(
                catalog,
                [preference],
                pass,
                isChild ? VoiceAge.Child : VoiceAge.Unknown)[preference];
        }
        IReadOnlyList<VoiceReference>[] pools =
            [.. ordered.Select(role => sharedPools[(
                role.Preference ?? CastingPreference.Unrestricted,
                role.Age == VoiceAge.Child)])];
        VoiceReference?[] hints =
            [.. ordered.Select(role =>
                pass.CarriedHints.TryGetValue(role.RoleKey, out VoiceReference? carried) ? carried : null)];
        List<VoiceReference>[] ranked =
            [.. ordered.Select((role, index) => Ranked(pools[index], role, pass.Round, hints[index], ages))];
        Dictionary<(string, string), int> cooccurrence = Cooccurrence(analysis);
        var holdersByVoice = new Dictionary<VoiceReference, List<string>>();
        foreach ((string roleKey, CastAssignment assignment) in assignments)
        {
            if (candidateKeys.Contains(roleKey))
                continue;
            AddHolder(holdersByVoice, assignment.Voice, roleKey);
        }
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
                AddHolder(holdersByVoice, voice, role.CharacterId ?? role.RoleKey);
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
                : LeastCooccurring(ranked[index], role, ages, usage, cooccurrence, holdersByVoice);
            filled.Add((role, chosen));
            usage[chosen] = usage.GetValueOrDefault(chosen) + 1;
            AddHolder(holdersByVoice, chosen, role.CharacterId ?? role.RoleKey);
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
    /// The pool's voices in this round's order: ascending age tier, then round rank, then provider
    /// and voice id as the collision tie-break, with the candidate's carried hint first when the
    /// pool offers it. The rank is stable FNV-1a over the round, the role, the provider, and the
    /// voice id, so nothing here depends on enumeration order. The result depends only on the
    /// pool, the role, the round, and the hint, so the plan builds it once per candidate and both
    /// phases read it.
    /// </summary>
    private static List<VoiceReference> Ranked(
        IReadOnlyCollection<VoiceReference> pool,
        CastRole role,
        int round,
        VoiceReference? hint,
        IReadOnlyDictionary<VoiceReference, VoiceAge> ages)
    {
        IEnumerable<VoiceReference> ranked = pool
            .Where(voice => voice != hint)
            .Select(voice => (
                Voice: voice,
                Tier: CastingEligibility.AgeTier(role.Age, ages.GetValueOrDefault(voice)),
                Rank: RoundRank(round, role, voice)))
            .OrderBy(candidate => candidate.Tier)
            .ThenBy(candidate => candidate.Rank)
            .ThenBy(candidate => candidate.Voice.Provider, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Voice.VoiceId, StringComparer.Ordinal)
            .Select(candidate => candidate.Voice);
        return hint is not null && pool.Contains(hint) ? [hint, .. ranked] : [.. ranked];
    }

    /// <summary>
    /// The dialogue co-occurrence weights: for every pair of attributed passages within five
    /// turns of each other in the same chapter, one count for that unordered character pair.
    /// Unattributed passages occupy a turn in the window but are never a node, and a character
    /// never co-occurs with itself. The sequence is the analysis's deterministic passage order,
    /// so the same analysis always builds the same matrix.
    /// </summary>
    private static Dictionary<(string, string), int> Cooccurrence(AnalysisResult analysis)
    {
        IReadOnlyList<DialoguePassage> passages = analysis.DialoguePassages();
        var weights = new Dictionary<(string, string), int>();
        for (int index = 0; index < passages.Count; index++)
        {
            string? left = passages[index].CharacterId;
            if (left is null)
                continue;
            int limit = Math.Min(passages.Count - 1, index + 5);
            for (int other = index + 1; other <= limit; other++)
            {
                if (passages[other].Span.SpineIndex != passages[index].Span.SpineIndex)
                    break;
                string? right = passages[other].CharacterId;
                if (right is null || string.Equals(left, right, StringComparison.Ordinal))
                    continue;
                (string, string) key = string.CompareOrdinal(left, right) < 0 ? (left, right) : (right, left);
                weights[key] = weights.GetValueOrDefault(key) + 1;
            }
        }
        return weights;
    }


    private static void AddHolder(
        Dictionary<VoiceReference, List<string>> holdersByVoice, VoiceReference voice, string characterKey)
    {
        if (!holdersByVoice.TryGetValue(voice, out List<string>? holders))
            holdersByVoice[voice] = [characterKey];
        else
            holders.Add(characterKey);
    }

    /// <summary>
    /// The reuse pick Phase B takes when no hint applies: the eligible voice minimizing the
    /// summed co-occurrence weight against every character currently holding it, then age tier,
    /// then the lowest usage count, with ties keeping the precomputed rank order. Two characters
    /// who speak in the same scene window therefore never share a voice while any voice held
    /// outside that window (or unused) remains in the pool.
    /// </summary>
    private static VoiceReference LeastCooccurring(
        List<VoiceReference> ranked,
        CastRole role,
        IReadOnlyDictionary<VoiceReference, VoiceAge> ages,
        IReadOnlyDictionary<VoiceReference, int> usage,
        IReadOnlyDictionary<(string, string), int> cooccurrence,
        IReadOnlyDictionary<VoiceReference, List<string>> holdersByVoice)
    {
        string self = role.CharacterId ?? role.RoleKey;
        VoiceReference best = ranked[0];
        int bestWeight = CooccurrenceWeight(self, best, cooccurrence, holdersByVoice);
        int bestTier = CastingEligibility.AgeTier(role.Age, ages.GetValueOrDefault(best));
        int bestUsage = usage.GetValueOrDefault(best);
        for (int index = 1; index < ranked.Count; index++)
        {
            VoiceReference voice = ranked[index];
            int weight = CooccurrenceWeight(self, voice, cooccurrence, holdersByVoice);
            int tier = CastingEligibility.AgeTier(role.Age, ages.GetValueOrDefault(voice));
            int count = usage.GetValueOrDefault(voice);
            if (weight < bestWeight
                || (weight == bestWeight && tier < bestTier)
                || (weight == bestWeight && tier == bestTier && count < bestUsage))
            {
                best = voice;
                bestWeight = weight;
                bestTier = tier;
                bestUsage = count;
            }
        }
        return best;
    }

    private static int CooccurrenceWeight(
        string self,
        VoiceReference voice,
        IReadOnlyDictionary<(string, string), int> cooccurrence,
        IReadOnlyDictionary<VoiceReference, List<string>> holdersByVoice)
    {
        if (!holdersByVoice.TryGetValue(voice, out List<string>? holders))
            return 0;
        int sum = 0;
        foreach (string holder in holders)
        {
            if (string.Equals(holder, self, StringComparison.Ordinal))
                continue;
            (string, string) key = string.CompareOrdinal(self, holder) < 0 ? (self, holder) : (holder, self);
            sum += cooccurrence.GetValueOrDefault(key);
        }
        return sum;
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
