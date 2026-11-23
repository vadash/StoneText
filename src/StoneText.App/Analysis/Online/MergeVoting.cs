using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts merge stage as a pure offline vote: five scripted votes at distinct
/// temperatures elect index groups, and a pair consensus that needs three votes when
/// all five land decides what survives. A malformed group is dropped on its own, but a
/// vote whose groups are all malformed is a failed vote. A null or thrown transport
/// answer is a failed vote that a fresh temperature replaces under the shared fan-out
/// cap; fewer than quorum survivors keep the input.
/// An entry-fixed temperature skips the spread: the transport carries the value.
/// Blocked pronoun and honorific variations are stripped before the prompt, and the
/// canonical name elected from each group is the most name-like, not the voted keep.
/// </summary>
public static class MergeVoting
{
    private const int VoteCount = 5;
    private const int SafetyMargin = 3;
    private const int RequiredVotes = 3;
    private const int FullConsensusVotes = 3;
    private const int PartialConsensusVotes = 2;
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
    /// <param name="cancellationToken">Stops the vote fan-out.</param>
    /// <param name="chapterText">
    /// The source text used to score canonical names by mention frequency; null scores zero.
    /// </param>
    /// <returns>The merged characters, or the input characters when quorum cannot form.</returns>
    public static async Task<IReadOnlyList<OnlineCharacter>> MergeAsync(
        IReadOnlyList<OnlineCharacter> characters,
        Func<IReadOnlyList<OnlinePromptMessage>, double, Task<string?>> transport,
        int parallel,
        double? fixedTemperature,
        Action<int, bool, int>? onVoteSettled,
        CancellationToken cancellationToken,
        string? chapterText = null)
    {
        var stripped = new List<OnlineCharacter>(characters.Count);
        foreach (OnlineCharacter character in characters)
        {
            IReadOnlyList<string> variations = NameBlocklist.Strip(character.Variations);
            stripped.Add(variations.Count == character.Variations.Count
                ? character
                : character with { Variations = variations });
        }

        List<OnlineCharacter> linked = LinkSharedNames(stripped, chapterText);
        if (linked.Count <= 1)
        {
            return linked;
        }

        IReadOnlyList<OnlinePromptMessage> prompt = MergePrompt.BuildMergePrompt(linked);
        int budget = Math.Min(60, (VoteCount + SafetyMargin) * (1 + MaxReplacementRounds));
        int cap = Math.Max(1, parallel);
        List<double> temps = fixedTemperature.HasValue
            ? Enumerable.Repeat(fixedTemperature.Value, budget).ToList()
            : SpreadTemps(budget);
        List<List<int[]>> votes = await CollectVotesAsync(prompt, transport, temps, cap, onVoteSettled, cancellationToken).ConfigureAwait(false);
        if (votes.Count < RequiredVotes)
        {
            return linked;
        }

        return ApplyMergeGroups(linked, BuildMergeConsensus(votes), chapterText);
    }

    /// <summary>
    /// The deterministic prepass: entries whose name forms link fold before the votes, so the
    /// votes only decide the residue. A canonical name equal to a whole variation of another
    /// entry, compared after trim and case folding, folds the pair with no token test: "Erf" is
    /// too short for a linkable token but still names the same person. A whole form links a
    /// token only when that token is at least four characters, uppercase-first as extracted, and
    /// not a pronoun, role label, or rank title. A token that appears in some canonical name
    /// links every entry that shares it, which folds "Grant" into "Grantyde" while a shared
    /// "dove" or "Majesty" variation links nothing. A viewpoint-flagged entry takes no part in
    /// this prepass, so only the vote quorum can fold it and its chapter attribution survives.
    /// </summary>
    private static List<OnlineCharacter> LinkSharedNames(List<OnlineCharacter> characters, string? chapterText)
    {
        UnionFind unionFind = new();
        Dictionary<string, int> canonicalOwners = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> formOwner = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<int>> tokenOwners = new(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < characters.Count; index++)
        {
            if (characters[index].ViewpointChapters.Count > 0)
            {
                continue;
            }

            string canonical = characters[index].CanonicalName.Trim();
            if (canonical.Length > 0)
            {
                canonicalOwners.TryAdd(canonical, index);
            }
        }

        for (int index = 0; index < characters.Count; index++)
        {
            OnlineCharacter character = characters[index];
            if (character.ViewpointChapters.Count > 0)
            {
                continue;
            }

            foreach (string form in Forms(character))
            {
                string trimmed = form.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (canonicalOwners.TryGetValue(trimmed, out int canonicalOwner))
                {
                    unionFind.Union(canonicalOwner, index);
                }

                if (!HasLinkToken(trimmed))
                {
                    continue;
                }

                if (formOwner.TryGetValue(trimmed, out int owner))
                {
                    unionFind.Union(owner, index);
                }
                else
                {
                    formOwner[trimmed] = index;
                }
            }

            foreach (string token in Tokens(character))
            {
                if (!IsLinkToken(token))
                {
                    continue;
                }

                if (!tokenOwners.TryGetValue(token, out List<int>? owners))
                {
                    owners = [];
                    tokenOwners[token] = owners;
                }

                if (owners.Count == 0 || owners[^1] != index)
                {
                    owners.Add(index);
                }
            }
        }

        foreach ((string token, List<int> owners) in tokenOwners)
        {
            if (owners.Count < 2
                || !owners.Any(owner => Tokens(characters[owner].CanonicalName).Contains(token, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            for (int index = 1; index < owners.Count; index++)
            {
                unionFind.Union(owners[0], owners[index]);
            }
        }

        List<int[]> groups = unionFind.Groups(characters.Count);
        return groups.Count == 0 ? characters : ApplyMergeGroups(characters, groups, chapterText);
    }

    private static IEnumerable<string> Forms(OnlineCharacter character) =>
        character.Variations.Prepend(character.CanonicalName);

    private static IEnumerable<string> Tokens(OnlineCharacter character) =>
        Forms(character).SelectMany(Tokens);

    private static IEnumerable<string> Tokens(string value)
    {
        int start = -1;
        for (int index = 0; index < value.Length; index++)
        {
            if (char.IsLetterOrDigit(value[index]))
            {
                start = start < 0 ? index : start;
                continue;
            }

            if (start >= 0)
            {
                yield return value[start..index];
                start = -1;
            }
        }

        if (start >= 0)
        {
            yield return value[start..];
        }
    }

    private static bool HasLinkToken(string value) => Tokens(value).Any(IsLinkToken);

    private static bool IsLinkToken(string token) =>
        token.Length >= 4
        && char.IsUpper(token[0])
        && !NameBlocklist.IsBlocked(token)
        && !NameBlocklist.IsRoleLabel(token)
        && !NameBlocklist.IsTitleStop(token);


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
        bool sawGroup = false;
        foreach (JsonElement group in merges.EnumerateArray())
        {
            sawGroup = true;
            int[]? members = ParseGroup(group);
            if (members is not null)
            {
                groups.Add(members);
            }
        }

        // An empty merges array is a valid "nothing merges" vote. If the model sent
        // groups but none parsed, the vote failed and a replacement temperature retries it.
        return sawGroup && groups.Count == 0 ? null : groups;
    }

    private static int[]? ParseGroup(JsonElement group)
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

        return members.Count < 2 ? null : members.ToArray();
    }

    private static List<int[]> BuildMergeConsensus(List<List<int[]>> votes)
    {
        // Five survivors need three matching votes per pair; three or four need two.
        int required = votes.Count >= VoteCount ? FullConsensusVotes : PartialConsensusVotes;
        Dictionary<string, int> pairCounts = new(StringComparer.Ordinal);

        foreach (List<int[]> vote in votes)
        {
            foreach (int[] group in vote)
            {
                if (group.Length < 2)
                {
                    continue;
                }

                int[] sorted = [.. group];
                Array.Sort(sorted);

                for (int i = 0; i < sorted.Length; i++)
                {
                    for (int j = i + 1; j < sorted.Length; j++)
                    {
                        string key = sorted[i] + "," + sorted[j];
                        pairCounts[key] = pairCounts.TryGetValue(key, out int count) ? count + 1 : 1;
                    }
                }
            }
        }

        List<(int First, int Second)> edges = [];
        foreach ((string key, int count) in pairCounts)
        {
            if (count >= required)
            {
                int comma = key.IndexOf(',');
                edges.Add((int.Parse(key[..comma]), int.Parse(key[(comma + 1)..])));
            }
        }

        UnionFind unionFind = new();
        foreach ((int first, int second) in edges)
        {
            unionFind.Union(first, second);
        }

        return unionFind.Groups();
    }

    private sealed class UnionFind
    {
        private readonly Dictionary<int, int> _parent = [];

        public int Find(int node)
        {
            if (!_parent.TryGetValue(node, out int parent))
            {
                _parent[node] = node;
                return node;
            }

            if (parent != node)
            {
                parent = Find(parent);
                _parent[node] = parent;
            }

            return parent;
        }

        public void Union(int first, int second)
        {
            int rootFirst = Find(first);
            int rootSecond = Find(second);
            if (rootFirst != rootSecond)
            {
                _parent[rootFirst] = rootSecond;
            }
        }

        /// <summary>Groups the nodes touched by the union calls in insertion order.</summary>
        public List<int[]> Groups()
        {
            Dictionary<int, List<int>> groups = [];
            foreach (int node in _parent.Keys.ToArray())
            {
                int root = Find(node);
                if (!groups.TryGetValue(root, out List<int>? members))
                {
                    members = [];
                    groups[root] = members;
                }

                members.Add(node);
            }

            return Ordered(groups);
        }

        /// <summary>Groups every node in index order, which makes the prepass output stable.</summary>
        public List<int[]> Groups(int count)
        {
            Dictionary<int, List<int>> groups = [];
            for (int node = 0; node < count; node++)
            {
                int root = Find(node);
                if (!groups.TryGetValue(root, out List<int>? members))
                {
                    members = [];
                    groups[root] = members;
                }

                members.Add(node);
            }

            return Ordered(groups);
        }

        private static List<int[]> Ordered(Dictionary<int, List<int>> groups)
        {
            List<int[]> result = [];
            foreach (List<int> members in groups.Values)
            {
                if (members.Count < 2)
                {
                    continue;
                }

                int[] ordered = [.. members];
                Array.Sort(ordered);
                result.Add(ordered);
            }

            return result;
        }
    }

    private static List<OnlineCharacter> ApplyMergeGroups(
        List<OnlineCharacter> characters,
        List<int[]> mergeGroups,
        string? chapterText)
    {
        HashSet<int> mergedIndices = [];
        List<OnlineCharacter> result = [];
        string? haystack = chapterText?.ToLowerInvariant();

        foreach (int[] group in mergeGroups)
        {
            if (group.Length < 2)
            {
                continue;
            }

            int keepIndex = ElectCanonical(characters, group, haystack);
            if (keepIndex < 0 || keepIndex >= characters.Count)
            {
                continue;
            }

            OnlineCharacter keep = characters[keepIndex];
            List<string> variations = [.. keep.Variations];
            string gender = keep.Gender;
            IReadOnlyList<int> viewpointChapters = keep.ViewpointChapters;
            foreach (int index in group.Where(index => index != keepIndex))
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

                viewpointChapters = OnlineCharacter.UnionViewpointChapters(
                    viewpointChapters,
                    absorbed.ViewpointChapters);
            }

            result.Add(new OnlineCharacter(keep.CanonicalName, variations, gender)
            {
                ViewpointChapters = viewpointChapters,
            });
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

    private static int ElectCanonical(
        List<OnlineCharacter> characters,
        int[] group,
        string? haystack)
    {
        int keep = -1;
        int keepScore = 0;
        int keepLength = 0;
        foreach (int index in group)
        {
            if (index < 0 || index >= characters.Count)
            {
                continue;
            }

            string canonical = characters[index].CanonicalName;
            int score = CanonicalScore(canonical, haystack);
            int length = canonical.Trim().Length;
            bool wins = keep < 0
                || score > keepScore
                || (score == keepScore && length > keepLength)
                || (score == keepScore && length == keepLength && index < keep);
            if (!wins)
            {
                continue;
            }

            keep = index;
            keepScore = score;
            keepLength = length;
        }

        return keep;
    }

    private static int CanonicalScore(string canonicalName, string? haystack)
    {
        string canonical = canonicalName.Trim();
        int properWords = canonical
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Count(word => char.IsUpper(word[0]));
        int frequency = haystack is null || canonical.Length == 0
            ? 0
            : FrequencyCull.CountWholeWord(haystack, canonical.ToLowerInvariant());
        int rolePenalty = NameBlocklist.IsRoleLabel(canonical) ? 2 : 0;
        return properWords + frequency - rolePenalty;
    }
}
