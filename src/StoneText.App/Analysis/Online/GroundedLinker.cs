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
internal static partial class GroundedLinker
{
    internal const int MaxPairs = 400;
    internal const int BatchSize = 20;

    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(GroundedLinker));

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

    private static string PairId(int offset) => "P" + (offset + 1);
}
