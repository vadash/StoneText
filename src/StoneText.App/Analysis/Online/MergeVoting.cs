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
/// A variation claimed in fewer than two extract outputs is hidden from the vote prompt,
/// and a vote pair counts only through equal canonicals or a shared form that clears the
/// same two-output claim bar.
/// </summary>
public static class MergeVoting
{
    private const int VoteCount = 5;
    private const int SafetyMargin = 3;
    private const int RequiredVotes = 3;
    private const int FullConsensusVotes = 3;
    private const int PartialConsensusVotes = 2;
    private const int RequiredClaimOutputs = 2;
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

        ClaimLedger ledger = new(stripped);
        IReadOnlyList<OnlinePromptMessage> prompt = MergePrompt.BuildMergePrompt(StripOnceClaimed(linked, ledger));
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

        return ApplyMergeGroups(linked, BuildMergeConsensus(votes, linked, ledger), chapterText);
    }

    /// <summary>
    /// The deterministic prepass: entries whose name forms link fold before the votes, so the
    /// votes only decide the residue. A link needs a name T that equals the whole canonical of
    /// one entry after trim and case folding, and the other side must claim T as a whole
    /// variation or a linkable token in at least two distinct extract outputs. A T equal to
    /// both canonicals links unconditionally. A linkable token is at least four characters,
    /// uppercase-first as extracted, and not a pronoun, role label, or rank title. One stray
    /// claim in a single output never folds, so a mistaken "Grantyde" variation cannot pull an
    /// unrelated character into another family. A viewpoint-flagged entry takes no part in this
    /// prepass, so only the vote quorum can fold it and its chapter attribution survives.
    /// </summary>
    private static List<OnlineCharacter> LinkSharedNames(List<OnlineCharacter> characters, string? chapterText)
    {
        UnionFind unionFind = new();
        Dictionary<string, List<int>> identities = new(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < characters.Count; index++)
        {
            OnlineCharacter character = characters[index];
            if (character.ViewpointChapters.Count > 0)
            {
                continue;
            }

            string canonical = character.CanonicalName.Trim();
            if (canonical.Length == 0)
            {
                continue;
            }

            if (!identities.TryGetValue(canonical, out List<int>? members))
            {
                members = [];
                identities[canonical] = members;
            }

            members.Add(index);
        }

        foreach (List<int> members in identities.Values)
        {
            for (int index = 1; index < members.Count; index++)
            {
                unionFind.Union(members[0], members[index]);
            }
        }

        foreach ((string canonical, List<int> owners) in identities)
        {
            foreach (List<int> claimants in identities.Values)
            {
                if (ReferenceEquals(owners, claimants)
                    || ClaimOutputs(characters, claimants, canonical) < RequiredClaimOutputs)
                {
                    continue;
                }

                unionFind.Union(owners[0], claimants[0]);
            }
        }

        List<int[]> groups = unionFind.Groups(characters.Count);
        return groups.Count == 0 ? characters : ApplyMergeGroups(characters, groups, chapterText);
    }

    private static int ClaimOutputs(List<OnlineCharacter> characters, List<int> claimants, string canonical)
    {
        HashSet<int> outputs = [];
        foreach (int index in claimants)
        {
            OnlineCharacter character = characters[index];
            if (Claims(character, canonical))
            {
                outputs.Add(OutputIdentity(character, index));
            }
        }

        return outputs.Count;
    }

    /// <summary>
    /// Hides each variation that no canonical group claims in at least two distinct extract
    /// outputs. A canonical name always stays, so an entry whose variations all fail the bar
    /// still reaches the prompt and votes on its canonical alone.
    /// </summary>
    private static List<OnlineCharacter> StripOnceClaimed(List<OnlineCharacter> characters, ClaimLedger ledger)
    {
        List<OnlineCharacter> result = new(characters.Count);
        bool stripped = false;
        foreach (OnlineCharacter character in characters)
        {
            List<string> kept = [];
            foreach (string variation in character.Variations)
            {
                if (ledger.MaxOutputs(variation) >= RequiredClaimOutputs)
                {
                    kept.Add(variation);
                }
            }

            if (kept.Count == character.Variations.Count)
            {
                result.Add(character);
                continue;
            }

            result.Add(character with { Variations = kept });
            stripped = true;
        }

        return stripped ? result : characters;
    }

    private static bool Claims(OnlineCharacter character, string canonical)
    {
        bool tokenTest = IsLinkToken(canonical);
        foreach (string form in Forms(character))
        {
            string trimmed = form.Trim();
            if (trimmed.Equals(canonical, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (tokenTest && Tokens(trimmed).Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int OutputIdentity(OnlineCharacter character, int index) =>
        character.ExtractOutput >= 0 ? character.ExtractOutput : index;

    private static IEnumerable<string> Forms(OnlineCharacter character) =>
        character.Variations.Prepend(character.CanonicalName);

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

    private static List<int[]> BuildMergeConsensus(
        List<List<int[]>> votes,
        IReadOnlyList<OnlineCharacter> characters,
        ClaimLedger ledger)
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
                        if (!PairCounts(characters, ledger, sorted[i], sorted[j]))
                        {
                            continue;
                        }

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

    /// <summary>
    /// A pair counts through equal canonicals or a shared form that clears the same
    /// claim-frequency bar as the prepass, so the vote cannot fold what the prepass rejects.
    /// </summary>
    private static bool PairCounts(
        IReadOnlyList<OnlineCharacter> characters,
        ClaimLedger ledger,
        int first,
        int second)
    {
        if (first < 0 || second < 0 || first >= characters.Count || second >= characters.Count)
        {
            return false;
        }

        OnlineCharacter left = characters[first];
        OnlineCharacter right = characters[second];
        if (left.CanonicalName.Trim().Equals(right.CanonicalName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return SharesTrustedForm(left, right, ledger) || SharesTrustedForm(right, left, ledger);
    }

    private static bool SharesTrustedForm(OnlineCharacter owner, OnlineCharacter claimant, ClaimLedger ledger)
    {
        foreach (string form in Forms(owner))
        {
            string trimmed = form.Trim();
            if (trimmed.Length > 0
                && Claims(claimant, trimmed)
                && ledger.MaxOutputs(trimmed) >= RequiredClaimOutputs)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The claim-frequency bar shared by the prompt strip and the consensus gate. A canonical
    /// group trusts a form when its members claim the form in at least two distinct extract
    /// outputs, which is exactly the count the link prepass applies.
    /// </summary>
    private sealed class ClaimLedger(List<OnlineCharacter> characters)
    {
        private readonly Dictionary<string, int> _maxOutputs = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<List<int>> _groups = BuildGroups(characters);

        public int MaxOutputs(string form)
        {
            string key = form.Trim();
            if (_maxOutputs.TryGetValue(key, out int cached))
            {
                return cached;
            }

            int max = 0;
            foreach (List<int> group in _groups)
            {
                max = Math.Max(max, ClaimOutputs(characters, group, key));
            }

            _maxOutputs[key] = max;
            return max;
        }

        private static List<List<int>> BuildGroups(List<OnlineCharacter> characters)
        {
            Dictionary<string, List<int>> groups = new(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < characters.Count; index++)
            {
                string canonical = characters[index].CanonicalName.Trim();
                if (canonical.Length == 0)
                {
                    continue;
                }

                if (!groups.TryGetValue(canonical, out List<int>? members))
                {
                    members = [];
                    groups[canonical] = members;
                }

                members.Add(index);
            }

            return [.. groups.Values];
        }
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
