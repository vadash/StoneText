using System.Text;
using Serilog;

namespace StoneText.App.Analysis.Online;

/// <summary>The candidate trigger that proposed a grounded pair, in ranking order.</summary>
internal enum GroundedTrigger
{
    Exact = 0,
    Alias = 1,
    Protagonist = 2,
    Token = 3,
    ShortToken = 4,
    Substring = 5,
    RoleProximity = 6,
}

/// <summary>One unordered cluster pair proposed for LLM linking, with its highest-ranked trigger.</summary>
internal sealed record GroundedCandidate(
    GroundedTrigger Trigger,
    SpeakerCluster Left,
    SpeakerCluster Right,
    int CombinedPassages,
    (int Min, int Max) OrdinalKey)
{
    internal int Rank => (int)Trigger;
}

/// <summary>
/// Grounded LLM linking between exact-name folding and the final Review projection. Candidate
/// pairs come only from deterministic name evidence, the model may accept only a high-confidence
/// match, and complete linkage then merges clusters without chaining a rejected pair. A failed
/// batch never fails the run; it resolves as no_match.
/// </summary>
internal static class GroundedLinker
{
    internal const int MaxPairs = 400;
    internal const int BatchSize = 20;

    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(GroundedLinker));

    /// <summary>
    /// Proposes candidate pairs from the non-system clusters, keeps the highest-ranked trigger per
    /// unordered pair, orders them deterministically, and caps the result at
    /// <see cref="MaxPairs"/>.
    /// </summary>
    internal static IReadOnlyList<GroundedCandidate> BuildCandidates(
        IReadOnlyList<SpeakerCluster> clusters)
    {
        ArgumentNullException.ThrowIfNull(clusters);

        List<ClusterFacts> facts = [];
        foreach (SpeakerCluster cluster in clusters)
        {
            if (!cluster.IsSystem && cluster.Occurrences.Count > 0)
            {
                facts.Add(new ClusterFacts(cluster));
            }
        }

        facts.Sort((left, right) => left.Ordinal.CompareTo(right.Ordinal));

        Dictionary<string, List<int>> foldableByName = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> aliasOwners = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<int>> normalizedNameOwners = new(StringComparer.OrdinalIgnoreCase);
        List<int> protagonists = [];
        List<int> namedViewpoints = [];
        Dictionary<string, List<int>> tokenOwners = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> allProperTokenOwners = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> shortTokenOwners = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> coreOwners = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> rawAliasCoreOwners = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> bareRoleOwners = new(StringComparer.Ordinal);
        for (int index = 0; index < facts.Count; index++)
        {
            ClusterFacts fact = facts[index];
            if (fact.Cluster.IsFoldable)
            {
                AddIndex(foldableByName, fact.NormalizedName, index);
            }

            AddIndex(normalizedNameOwners, fact.NormalizedName, index);
            foreach (string alias in fact.AliasSet)
            {
                AddIndex(aliasOwners, alias, index);
            }

            if (fact.IsProtagonist)
            {
                protagonists.Add(index);
            }

            if (fact.HasNamedViewpoint)
            {
                namedViewpoints.Add(index);
            }

            if (fact.Proper)
            {
                foreach (string token in fact.Tokens)
                {
                    AddIndex(tokenOwners, token, index);
                }

                foreach (string token in fact.AllProperTokens)
                {
                    AddIndex(allProperTokenOwners, token, index);
                }

                if (fact.ShortNameToken is not null)
                {
                    AddIndex(shortTokenOwners, fact.ShortNameToken, index);
                }

                if (fact.Core.Length >= 4)
                {
                    AddIndex(coreOwners, fact.Core, index);
                }

                foreach (string core in fact.RawAliasCores)
                {
                    AddIndex(rawAliasCoreOwners, core, index);
                }
            }

            if (fact.IsBareRole)
            {
                AddIndex(bareRoleOwners, fact.Core, index);
            }
        }

        HashSet<(int Left, int Right)> pairs = [];
        void AddPair(int first, int second)
        {
            if (first == second)
            {
                return;
            }

            pairs.Add(first < second ? (first, second) : (second, first));
        }

        foreach (List<int> owners in foldableByName.Values)
        {
            for (int left = 0; left < owners.Count; left++)
            {
                for (int right = left + 1; right < owners.Count; right++)
                {
                    AddPair(owners[left], owners[right]);
                }
            }
        }

        for (int index = 0; index < facts.Count; index++)
        {
            ClusterFacts fact = facts[index];
            foreach (string alias in fact.AliasSet)
            {
                if (aliasOwners.TryGetValue(alias, out List<int>? aliasMatches))
                {
                    foreach (int other in aliasMatches)
                    {
                        AddPair(index, other);
                    }
                }

                if (normalizedNameOwners.TryGetValue(alias, out List<int>? namedMatches))
                {
                    foreach (int other in namedMatches)
                    {
                        AddPair(index, other);
                    }
                }
            }

            if (aliasOwners.TryGetValue(fact.NormalizedName, out List<int>? normalizedAliasMatches))
            {
                foreach (int other in normalizedAliasMatches)
                {
                    AddPair(index, other);
                }
            }
        }

        foreach (int protagonist in protagonists)
        {
            foreach (int viewpoint in namedViewpoints)
            {
                AddPair(protagonist, viewpoint);
            }
        }

        for (int index = 0; index < facts.Count; index++)
        {
            ClusterFacts fact = facts[index];
            if (!fact.Proper)
            {
                continue;
            }

            foreach (string token in fact.Tokens)
            {
                if (tokenOwners.TryGetValue(token, out List<int>? tokenMatches))
                {
                    foreach (int other in tokenMatches)
                    {
                        AddPair(index, other);
                    }
                }
            }
        }

        for (int index = 0; index < facts.Count; index++)
        {
            ClusterFacts fact = facts[index];
            if (!fact.Proper)
            {
                continue;
            }

            if (fact.ShortNameToken is not null
                && allProperTokenOwners.TryGetValue(
                    fact.ShortNameToken,
                    out List<int>? allProperMatches))
            {
                foreach (int other in allProperMatches)
                {
                    AddPair(index, other);
                }
            }

            foreach (string token in fact.AllProperTokens)
            {
                if (shortTokenOwners.TryGetValue(token, out List<int>? shortTokenMatches))
                {
                    foreach (int other in shortTokenMatches)
                    {
                        AddPair(index, other);
                    }
                }
            }
        }

        foreach ((string core, List<int> outerOwners) in coreOwners)
        {
            for (int start = 0; start + 4 <= core.Length; start++)
            {
                for (int length = 4; start + length <= core.Length; length++)
                {
                    if (!coreOwners.TryGetValue(
                        core.Substring(start, length),
                        out List<int>? innerOwners))
                    {
                        continue;
                    }

                    foreach (int outer in outerOwners)
                    {
                        foreach (int inner in innerOwners)
                        {
                            AddPair(outer, inner);
                        }
                    }
                }
            }
        }

        for (int index = 0; index < facts.Count; index++)
        {
            ClusterFacts fact = facts[index];
            if (fact.IsBareRole
                && rawAliasCoreOwners.TryGetValue(fact.Core, out List<int>? properMatches))
            {
                foreach (int other in properMatches)
                {
                    AddPair(index, other);
                }
            }

            if (fact.Proper)
            {
                foreach (string core in fact.RawAliasCores)
                {
                    if (bareRoleOwners.TryGetValue(core, out List<int>? bareMatches))
                    {
                        foreach (int other in bareMatches)
                        {
                            AddPair(index, other);
                        }
                    }
                }
            }
        }

        Dictionary<(int Min, int Max), GroundedCandidate> unique = [];
        foreach ((int leftIndex, int rightIndex) in pairs)
        {
            ClusterFacts left = facts[leftIndex];
            ClusterFacts right = facts[rightIndex];
            if (left.Cluster.BlockIndices.Overlaps(right.Cluster.BlockIndices)
                || HasGenderConflict(left.Genders, right.Genders))
            {
                continue;
            }

            (int Min, int Max) key = (left.Ordinal, right.Ordinal);
            int gap = SpeakerClusters.ChapterGap(left.Cluster, right.Cluster);
            Consider(unique, key, left, right, GroundedTrigger.Exact, left.ExactWith(right, gap));
            Consider(unique, key, left, right, GroundedTrigger.Alias, left.AliasWith(right));
            Consider(
                unique,
                key,
                left,
                right,
                GroundedTrigger.Protagonist,
                left.ProtagonistWith(right));
            Consider(unique, key, left, right, GroundedTrigger.Token, left.TokenWith(right));
            Consider(
                unique,
                key,
                left,
                right,
                GroundedTrigger.ShortToken,
                left.ShortTokenWith(right));
            Consider(
                unique,
                key,
                left,
                right,
                GroundedTrigger.Substring,
                left.SubstringWith(right));
            Consider(
                unique,
                key,
                left,
                right,
                GroundedTrigger.RoleProximity,
                left.RoleProximityWith(right, gap));
        }

        List<GroundedCandidate> ordered = [.. unique.Values];
        ordered.Sort(CompareCandidates);
        int dropped = ordered.Count - MaxPairs;
        if (dropped > 0)
        {
            ordered.RemoveRange(MaxPairs, dropped);
            Log.Warning(
                "Online pipeline {OnlineEvent}: the stage 2 candidate cap dropped {DroppedPairs} deduplicated pairs above {Cap}.",
                "stage2-cap",
                dropped,
                MaxPairs);
        }

        return ordered;
    }

    /// <summary>
    /// Sends the capped candidates in concurrent batches of twenty bounded by the wire concurrency
    /// cap, retries each batch once, and merges the accepted pairs under complete linkage.
    /// Cancellation propagates; every other Stage 2 failure resolves that batch as no_match.
    /// </summary>
    internal static async Task<IReadOnlyList<SpeakerCluster>> LinkAsync(
        IReadOnlyList<SpeakerCluster> clusters,
        OnlineWireClient wire,
        bool streaming,
        Action<int, int>? batchCompleted,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clusters);
        ArgumentNullException.ThrowIfNull(wire);

        List<SpeakerCluster> ordered = [.. clusters.OrderBy(cluster => cluster.Ordinal)];
        IReadOnlyList<GroundedCandidate> candidates = BuildCandidates(ordered);
        if (candidates.Count == 0)
        {
            return ordered;
        }

        int batchCount = (candidates.Count + BatchSize - 1) / BatchSize;
        var outcomes = new (HashSet<string> Accepted, HashSet<string> Rejected)[batchCount];
        int completed = 0;
        object progressGate = new();
        await Parallel.ForEachAsync(
            Enumerable.Range(0, batchCount),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, wire.MaxConcurrency),
                CancellationToken = cancellationToken,
            },
            async (batchIndex, token) =>
            {
                token.ThrowIfCancellationRequested();
                int start = batchIndex * BatchSize;
                int length = Math.Min(BatchSize, candidates.Count - start);
                List<GroundedCandidate> batch = new(length);
                for (int offset = 0; offset < length; offset++)
                {
                    batch.Add(candidates[start + offset]);
                }

                outcomes[batchIndex] = await AskAsync(
                    batch,
                    batchIndex + 1,
                    wire,
                    streaming,
                    token).ConfigureAwait(false);
                lock (progressGate)
                {
                    int done = Interlocked.Increment(ref completed);
                    batchCompleted?.Invoke(done, batchCount);
                }
            }).ConfigureAwait(false);

        List<GroundedCandidate> accepted = [];
        List<GroundedCandidate> rejected = [];
        // Merge is order-sensitive, so flatten by batch index and offset, not completion order.
        for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
        {
            int start = batchIndex * BatchSize;
            int length = Math.Min(BatchSize, candidates.Count - start);
            (HashSet<string> acceptedIds, HashSet<string> rejectedIds) = outcomes[batchIndex];
            for (int offset = 0; offset < length; offset++)
            {
                string pairId = PairId(offset);
                if (acceptedIds.Contains(pairId))
                {
                    accepted.Add(candidates[start + offset]);
                }
                else if (rejectedIds.Contains(pairId))
                {
                    rejected.Add(candidates[start + offset]);
                }
            }
        }

        return Merge(ordered, accepted, rejected);
    }

    private static async Task<(HashSet<string> Accepted, HashSet<string> Rejected)> AskAsync(
        List<GroundedCandidate> batch,
        int batchNumber,
        OnlineWireClient wire,
        bool streaming,
        CancellationToken cancellationToken)
    {
        string batchName = "stage2/batch-" + batchNumber;
        IReadOnlyList<OnlinePromptMessage> messages = StageTwoPrompt.BuildMessages(batch);
        List<string> pairIds = new(batch.Count);
        for (int offset = 0; offset < batch.Count; offset++)
        {
            pairIds.Add(PairId(offset));
        }

        double temperature = wire.FixedTemperature ?? 0;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                string json = await wire.ChatAsync(
                    messages,
                    batchName,
                    temperature,
                    streaming,
                    cancellationToken).ConfigureAwait(false);
                return StageTwoResponse.Parse(json, pairIds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (attempt == 0)
            {
                Log.Warning(
                    "Online pipeline {OnlineEvent}: stage 2 batch {Batch} failed on attempt {Attempt}: {Message}. Retrying once.",
                    "stage2-batch-retry",
                    batchName,
                    attempt + 1,
                    exception.Message);
            }
            catch (Exception exception)
            {
                Log.Warning(
                    "Online pipeline {OnlineEvent}: stage 2 batch {Batch} failed twice: {Message}. Its {Pairs} pairs resolve as no_match.",
                    "stage2-batch-failed",
                    batchName,
                    exception.Message,
                    batch.Count);
                return ([], new HashSet<string>(pairIds, StringComparer.Ordinal));
            }
        }

        return ([], new HashSet<string>(pairIds, StringComparer.Ordinal));
    }

    private static List<SpeakerCluster> Merge(
        List<SpeakerCluster> ordered,
        List<GroundedCandidate> accepted,
        List<GroundedCandidate> rejected)
    {
        int count = ordered.Count;
        Dictionary<SpeakerCluster, int> indexByCluster = new(ReferenceEqualityComparer.Instance);
        HashSet<int>[] blocks = new HashSet<int>[count];
        HashSet<string>[] genders = new HashSet<string>[count];
        int[] parent = new int[count];
        for (int index = 0; index < count; index++)
        {
            indexByCluster[ordered[index]] = index;
            blocks[index] = new HashSet<int>(ordered[index].BlockIndices);
            genders[index] = new HashSet<string>(StringComparer.Ordinal);
            foreach (StageOneOccurrence occurrence in ordered[index].Occurrences)
            {
                string gender = occurrence.Gender.Trim().ToLowerInvariant();
                if (gender is "male" or "female")
                {
                    genders[index].Add(gender);
                }
            }

            parent[index] = index;
        }

        List<(int First, int Second)> rejectedPairs = new(rejected.Count);
        foreach (GroundedCandidate candidate in rejected)
        {
            rejectedPairs.Add((indexByCluster[candidate.Left], indexByCluster[candidate.Right]));
        }

        int Find(int index)
        {
            while (parent[index] != index)
            {
                parent[index] = parent[parent[index]];
                index = parent[index];
            }

            return index;
        }

        foreach (GroundedCandidate candidate in accepted)
        {
            int left = Find(indexByCluster[candidate.Left]);
            int right = Find(indexByCluster[candidate.Right]);
            if (left == right
                || blocks[left].Overlaps(blocks[right])
                || HasGenderConflict(genders[left], genders[right]))
            {
                continue;
            }

            bool blocked = false;
            foreach ((int first, int second) in rejectedPairs)
            {
                int firstRoot = Find(first);
                int secondRoot = Find(second);
                if ((firstRoot == left && secondRoot == right)
                    || (firstRoot == right && secondRoot == left))
                {
                    blocked = true;
                    break;
                }
            }

            if (blocked)
            {
                continue;
            }

            int keep = ordered[left].Ordinal <= ordered[right].Ordinal ? left : right;
            int drop = keep == left ? right : left;
            parent[drop] = keep;
            blocks[keep].UnionWith(blocks[drop]);
            genders[keep].UnionWith(genders[drop]);
        }

        Dictionary<int, List<int>> groups = [];
        for (int index = 0; index < count; index++)
        {
            int root = Find(index);
            if (!groups.TryGetValue(root, out List<int>? group))
            {
                group = [];
                groups[root] = group;
            }

            group.Add(index);
        }

        List<SpeakerCluster> rebuilt = new(groups.Count);
        foreach (List<int> group in groups.Values)
        {
            group.Sort();
            if (group.Count == 1)
            {
                rebuilt.Add(ordered[group[0]]);
                continue;
            }

            int first = group[0];
            SpeakerCluster merged = new(
                ordered[first].Ordinal,
                ordered[first].Key,
                isSystem: false,
                isFoldable: false);
            List<StageOneOccurrence> occurrences = [.. group.SelectMany(
                index => ordered[index].Occurrences)];
            occurrences.Sort(SpeakerClusters.CompareReadingOrder);
            for (int index = 0; index < occurrences.Count; index++)
            {
                merged.Add(occurrences[index], index);
            }

            rebuilt.Add(merged);
        }

        rebuilt.Sort((left, right) => left.Ordinal.CompareTo(right.Ordinal));
        return rebuilt;
    }

    private static bool HasGenderConflict(HashSet<string> left, HashSet<string> right) =>
        (left.Contains("male") && right.Contains("female"))
        || (left.Contains("female") && right.Contains("male"));

    /// <summary>Appends one fact index to the postings list for a key.</summary>
    private static void AddIndex(Dictionary<string, List<int>> index, string key, int owner)
    {
        if (!index.TryGetValue(key, out List<int>? owners))
        {
            owners = [];
            index[key] = owners;
        }

        owners.Add(owner);
    }

    private static void Consider(
        Dictionary<(int Min, int Max), GroundedCandidate> unique,
        (int Min, int Max) key,
        ClusterFacts left,
        ClusterFacts right,
        GroundedTrigger trigger,
        bool applies)
    {
        if (!applies)
        {
            return;
        }

        if (!unique.TryGetValue(key, out GroundedCandidate? existing)
            || (int)trigger < existing.Rank)
        {
            unique[key] = new GroundedCandidate(
                trigger,
                left.Cluster,
                right.Cluster,
                left.Passages + right.Passages,
                key);
        }
    }

    private static int CompareCandidates(GroundedCandidate left, GroundedCandidate right)
    {
        int comparison = left.Rank.CompareTo(right.Rank);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = right.CombinedPassages.CompareTo(left.CombinedPassages);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.OrdinalKey.Min.CompareTo(right.OrdinalKey.Min);
        return comparison != 0
            ? comparison
            : left.OrdinalKey.Max.CompareTo(right.OrdinalKey.Max);
    }

    private static string PairId(int offset) => "P" + (offset + 1);

    /// <summary>
    /// The comparison core the ticket defines: trim, case-fold, FormC, drop punctuation, collapse
    /// whitespace, and strip one leading "the ". A bare "the majordomo" therefore equals
    /// "Majordomo", while "the guard" does not equal "Guard at Comms".
    /// </summary>
    internal static string NormalizeCore(string value)
    {
        string composed = value.Normalize(NormalizationForm.FormC);
        StringBuilder builder = new(composed.Length);
        bool pendingSpace = false;
        foreach (char character in composed)
        {
            if (char.IsLetterOrDigit(character))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(char.ToLowerInvariant(character));
                pendingSpace = false;
            }
            else if (char.IsWhiteSpace(character))
            {
                pendingSpace = true;
            }
        }

        string core = builder.ToString();
        return core.StartsWith("the ", StringComparison.Ordinal) ? core[4..] : core;
    }

    private sealed class ClusterFacts
    {
        internal ClusterFacts(SpeakerCluster cluster)
        {
            Cluster = cluster;
            Ordinal = cluster.Ordinal;
            Name = SpeakerClusters.ElectName(cluster);
            NormalizedName = SpeakerClusters.NormalizeName(Name);
            Core = NormalizeCore(Name);
            Proper = cluster.Occurrences.All(occurrence => occurrence.Proper && StageOneProjection.IsProperName(occurrence.Name));
            IsProtagonist = StageOneProjection.IsProtagonist(Name);
            Passages = cluster.Occurrences.Sum(occurrence => occurrence.SentenceIndices.Count);
            HasNamedViewpoint = cluster.Occurrences.Any(
                occurrence => occurrence.Viewpoint && occurrence.Proper && StageOneProjection.IsProperName(occurrence.Name));
            HashSet<string> genders = new(StringComparer.Ordinal);
            foreach (StageOneOccurrence occurrence in cluster.Occurrences)
            {
                string gender = occurrence.Gender.Trim().ToLowerInvariant();
                if (gender is "male" or "female")
                {
                    genders.Add(gender);
                }
            }

            Genders = genders;

            HashSet<string> aliasSet = new(StringComparer.OrdinalIgnoreCase);
            foreach (StageOneOccurrence occurrence in cluster.Occurrences)
            {
                foreach (string rawAlias in occurrence.CleanedAliases)
                {
                    string alias = rawAlias.Trim();
                    if (alias.Length > 0)
                    {
                        aliasSet.Add(alias);
                    }
                }
            }

            AliasSet = aliasSet;

            HashSet<string> rawAliasCores = new(StringComparer.Ordinal);
            foreach (StageOneOccurrence occurrence in cluster.Occurrences)
            {
                foreach (string rawAlias in occurrence.Aliases)
                {
                    string core = NormalizeCore(rawAlias);
                    if (core.Length > 0)
                    {
                        rawAliasCores.Add(core);
                    }
                }
            }

            RawAliasCores = rawAliasCores;

            HashSet<string> tokens = new(StringComparer.Ordinal);
            HashSet<string> allProperTokens = new(StringComparer.Ordinal);
            string? shortNameToken = null;
            List<string> nameTokens = StageOneProjection.Tokenize(Name);
            foreach (string token in nameTokens)
            {
                string folded = token.ToLowerInvariant();
                if (StageOneProjection.IsArticle(folded)
                    || NameBlocklist.IsBlocked(folded)
                    || NameBlocklist.IsTitleStop(folded)
                    || NameBlocklist.IsRoleLabel(folded))
                {
                    continue;
                }

                allProperTokens.Add(folded);
                if (folded.Length >= 4)
                {
                    tokens.Add(folded);
                }
            }

            if (nameTokens.Count == 1)
            {
                string folded = nameTokens[0].ToLowerInvariant();
                if (folded.Length is 2 or 3 && allProperTokens.Contains(folded))
                {
                    shortNameToken = folded;
                }
            }

            Tokens = tokens;
            AllProperTokens = allProperTokens;
            ShortNameToken = shortNameToken;
        }

        internal SpeakerCluster Cluster { get; }

        internal int Ordinal { get; }

        internal string Name { get; }

        internal string NormalizedName { get; }

        internal string Core { get; }

        internal bool Proper { get; }

        internal bool IsProtagonist { get; }

        internal int Passages { get; }

        internal bool HasNamedViewpoint { get; }

        internal HashSet<string> Genders { get; }

        internal HashSet<string> AliasSet { get; }

        internal HashSet<string> RawAliasCores { get; }

        internal HashSet<string> Tokens { get; }

        internal HashSet<string> AllProperTokens { get; }

        internal string? ShortNameToken { get; }

        /// <summary>True when the fact is neither proper nor the protagonist.</summary>
        internal bool IsBareRole => !Proper && !IsProtagonist;

        internal bool ExactWith(ClusterFacts other, int gap) =>
            Cluster.IsFoldable
            && other.Cluster.IsFoldable
            && string.Equals(NormalizedName, other.NormalizedName, StringComparison.Ordinal)
            && gap > 2;

        internal bool AliasWith(ClusterFacts other) =>
            AliasSet.Overlaps(other.AliasSet)
            || AliasSet.Contains(other.NormalizedName)
            || other.AliasSet.Contains(NormalizedName);

        internal bool ProtagonistWith(ClusterFacts other) =>
            (IsProtagonist && other.HasNamedViewpoint)
            || (other.IsProtagonist && HasNamedViewpoint);

        internal bool TokenWith(ClusterFacts other) =>
            Proper && other.Proper && Tokens.Overlaps(other.Tokens);

        internal bool ShortTokenWith(ClusterFacts other) =>
            Proper
            && other.Proper
            && ((ShortNameToken is not null && other.AllProperTokens.Contains(ShortNameToken))
                || (other.ShortNameToken is not null && AllProperTokens.Contains(other.ShortNameToken)));

        internal bool SubstringWith(ClusterFacts other)
        {
            if (!Proper
                || !other.Proper
                || string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase)
                || Core.Length < 4
                || other.Core.Length < 4)
            {
                return false;
            }

            return Core.Contains(other.Core, StringComparison.Ordinal)
                || other.Core.Contains(Core, StringComparison.Ordinal);
        }

        internal bool RoleProximityWith(ClusterFacts other, int gap) =>
            gap <= 2
            && ((IsBareRole && other.Proper && other.RawAliasCores.Contains(Core))
                || (other.IsBareRole && Proper && RawAliasCores.Contains(other.Core)));
    }
}
