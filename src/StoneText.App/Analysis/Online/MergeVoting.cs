using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts merge stage as a pure offline vote: five scripted votes at distinct
/// temperatures elect index groups, and the fixed quorum decides what survives.
/// A null or thrown transport answer is a failed vote that a fresh temperature
/// replaces under the shared fan-out cap; fewer than quorum survivors keep the input.
/// An entry-fixed temperature skips the spread: the transport carries the value.
/// </summary>
public static class MergeVoting
{
    private const int VoteCount = 5;
    private const int SafetyMargin = 3;
    private const int RequiredVotes = 3;
    private const int MaxReplacementRounds = 1;
    private const double MinTemperature = 0.1;
    private const double MaxTemperature = 0.7;

    /// <summary>
    /// Merges the characters that reach pair consensus across the gathered votes.
    /// Overcap fan-out keeps need plus margin attempts in flight under the cap;
    /// a fixed entry temperature reuses one value for every attempt.
    /// </summary>
    /// <param name="characters">The extracted characters in merge-prompt order.</param>
    /// <param name="transport">
    /// One vote: the merge prompt plus a distinct temperature, answering the merge JSON
    /// or null on failure. A throw counts as a failure too.
    /// </param>
    /// <param name="parallel">Max attempts in flight; extra capacity fans out replacements early.</param>
    /// <param name="fixedTemperature">
    /// Entry-fixed temperature: every attempt carries it and no spread is drawn.
    /// </param>
    /// <param name="onVoteSettled">Per-vote progress: attempt number, success, and survivors so far.</param>
    /// <returns>The merged characters, or the input characters when quorum cannot form.</returns>
    public static async Task<IReadOnlyList<OnlineCharacter>> MergeAsync(
        IReadOnlyList<OnlineCharacter> characters,
        Func<IReadOnlyList<OnlinePromptMessage>, double, Task<string?>> transport,
        int parallel,
        double? fixedTemperature,
        Action<int, bool, int>? onVoteSettled,
        CancellationToken cancellationToken)
    {
        if (characters.Count <= 1)
        {
            return characters;
        }

        IReadOnlyList<OnlinePromptMessage> prompt = MergePrompt.BuildMergePrompt(characters);
        int budget = Math.Min(60, (VoteCount + SafetyMargin) * (1 + MaxReplacementRounds));
        int cap = Math.Max(1, parallel);
        List<double> temps = fixedTemperature.HasValue
            ? Enumerable.Repeat(fixedTemperature.Value, budget).ToList()
            : SpreadTemps(budget);
        List<List<int[]>> votes = await CollectVotesAsync(prompt, transport, temps, cap, onVoteSettled, cancellationToken).ConfigureAwait(false);
        if (votes.Count < RequiredVotes)
        {
            return characters;
        }

        return ApplyMergeGroups(characters, BuildMergeConsensus(votes));
    }


    private static List<double> SpreadTemps(int count)
    {
        List<double> temps = [];
        double step = count > 1 ? (MaxTemperature - MinTemperature) / (count - 1) : 0;
        for (int i = 0; i < count; i++)
        {
            temps.Add(Math.Round((MinTemperature + i * step) * 100, MidpointRounding.AwayFromZero) / 100);
        }

        for (int i = temps.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (temps[i], temps[j]) = (temps[j], temps[i]);
        }

        return temps;
    }

    private static async Task<List<List<int[]>>> CollectVotesAsync(
        IReadOnlyList<OnlinePromptMessage> prompt,
        Func<IReadOnlyList<OnlinePromptMessage>, double, Task<string?>> transport,
        List<double> temps,
        int parallel,
        Action<int, bool, int>? onVoteSettled,
        CancellationToken cancellationToken)
    {
        Queue<double> queue = new(temps);
        List<List<int[]>> votes = [];
        object gate = new();
        int workers = Math.Max(1, Math.Min(parallel, temps.Count));
        int attempts = 0;

        async Task GatherAsync()
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double temp;
                lock (gate)
                {
                    if (votes.Count >= VoteCount || queue.Count == 0)
                    {
                        return;
                    }

                    temp = queue.Dequeue();
                    attempts++;
                }

                int attempt = Volatile.Read(ref attempts);
                List<int[]>? vote = await CastVoteAsync(prompt, transport, temp).ConfigureAwait(false);

                Action<int, bool, int>? settled;
                int survivors;
                lock (gate)
                {
                    if (vote is not null && votes.Count < VoteCount)
                    {
                        votes.Add(vote);
                    }

                    survivors = votes.Count;
                    settled = onVoteSettled;
                }

                settled?.Invoke(attempt, vote is not null, survivors);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => GatherAsync())).ConfigureAwait(false);
        return votes.Count > VoteCount ? votes.GetRange(0, VoteCount) : votes;
    }



    private static async Task<List<int[]>?> CastVoteAsync(
        IReadOnlyList<OnlinePromptMessage> prompt,
        Func<IReadOnlyList<OnlinePromptMessage>, double, Task<string?>> transport,
        double temp)
    {
        string? json;
        try
        {
            json = await transport(prompt, temp).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }

        if (json is null)
        {
            return null;
        }

        try
        {
            return ParseMerges(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static List<int[]>? ParseMerges(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("merges", out JsonElement merges)
            || merges.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        List<int[]> groups = [];
        foreach (JsonElement group in merges.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<int> members = [];
            foreach (JsonElement member in group.EnumerateArray())
            {
                if (member.ValueKind != JsonValueKind.Number || !member.TryGetInt32(out int index) || index < 0)
                {
                    return null;
                }

                members.Add(index);
            }

            if (members.Count < 2)
            {
                return null;
            }

            groups.Add(members.ToArray());
        }

        return groups;
    }

    private static List<int[]> BuildMergeConsensus(List<List<int[]>> votes)
    {
        Dictionary<string, int> pairCounts = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> keepVotes = new(StringComparer.Ordinal);

        foreach (List<int[]> vote in votes)
        {
            foreach (int[] group in vote)
            {
                if (group.Length < 2)
                {
                    continue;
                }

                int keep = group[0];
                int[] sorted = [.. group];
                Array.Sort(sorted);

                for (int i = 0; i < sorted.Length; i++)
                {
                    for (int j = i + 1; j < sorted.Length; j++)
                    {
                        string key = sorted[i] + "," + sorted[j];
                        pairCounts[key] = pairCounts.TryGetValue(key, out int count) ? count + 1 : 1;
                        if (!keepVotes.TryGetValue(key, out List<int>? keeps))
                        {
                            keeps = [];
                            keepVotes[key] = keeps;
                        }

                        keeps.Add(keep);
                    }
                }
            }
        }

        List<(int First, int Second)> edges = [];
        foreach ((string key, int count) in pairCounts)
        {
            if (count >= 2)
            {
                int comma = key.IndexOf(',');
                edges.Add((int.Parse(key[..comma]), int.Parse(key[(comma + 1)..])));
            }
        }

        Dictionary<int, int> parent = [];
        int Find(int x)
        {
            if (!parent.TryGetValue(x, out int p))
            {
                parent[x] = x;
                return x;
            }

            if (p != x)
            {
                p = Find(p);
                parent[x] = p;
            }

            return p;
        }

        void Union(int x, int y)
        {
            int px = Find(x);
            int py = Find(y);
            if (px != py)
            {
                parent[px] = py;
            }
        }

        foreach ((int first, int second) in edges)
        {
            Union(first, second);
        }

        Dictionary<int, List<int>> groups = [];
        foreach (int node in parent.Keys.ToArray())
        {
            int root = Find(node);
            if (!groups.TryGetValue(root, out List<int>? members))
            {
                members = [];
                groups[root] = members;
            }

            members.Add(node);
        }

        List<int[]> result = [];
        foreach (List<int> members in groups.Values)
        {
            if (members.Count < 2)
            {
                continue;
            }

            Dictionary<int, int> keepCounts = [];
            int[] sorted = [.. members];
            Array.Sort(sorted);
            for (int i = 0; i < sorted.Length; i++)
            {
                for (int j = i + 1; j < sorted.Length; j++)
                {
                    if (keepVotes.TryGetValue(sorted[i] + "," + sorted[j], out List<int>? keeps))
                    {
                        foreach (int keep in keeps)
                        {
                            if (members.Contains(keep))
                            {
                                keepCounts[keep] = keepCounts.TryGetValue(keep, out int count) ? count + 1 : 1;
                            }
                        }
                    }
                }
            }

            int keepIndex = members.Min();
            int maxVotes = 0;
            foreach ((int index, int count) in keepCounts)
            {
                if (count > maxVotes)
                {
                    maxVotes = count;
                    keepIndex = index;
                }
            }

            List<int> ordered = [keepIndex];
            ordered.AddRange(members.Where(member => member != keepIndex));
            result.Add(ordered.ToArray());
        }

        return result;
    }

    private static List<OnlineCharacter> ApplyMergeGroups(IReadOnlyList<OnlineCharacter> characters, List<int[]> mergeGroups)
    {
        HashSet<int> mergedIndices = [];
        List<OnlineCharacter> result = [];

        foreach (int[] group in mergeGroups)
        {
            if (group.Length < 2)
            {
                continue;
            }

            int keepIndex = group[0];
            if (keepIndex < 0 || keepIndex >= characters.Count)
            {
                continue;
            }

            OnlineCharacter keep = characters[keepIndex];
            List<string> variations = [.. keep.Variations];
            string gender = keep.Gender;
            foreach (int index in group.Skip(1))
            {
                if (index < 0 || index >= characters.Count)
                {
                    continue;
                }

                OnlineCharacter absorbed = characters[index];
                foreach (string variation in absorbed.Variations)
                {
                    if (!variations.Contains(variation))
                    {
                        variations.Add(variation);
                    }
                }

                if (gender == "unknown" && absorbed.Gender != "unknown")
                {
                    gender = absorbed.Gender;
                }
            }

            result.Add(new OnlineCharacter(keep.CanonicalName, variations, gender));
            foreach (int index in group)
            {
                mergedIndices.Add(index);
            }
        }

        for (int i = 0; i < characters.Count; i++)
        {
            if (!mergedIndices.Contains(i))
            {
                result.Add(characters[i]);
            }
        }

        return result;
    }
}
