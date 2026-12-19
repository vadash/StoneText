namespace StoneText.App.Analysis.Online;

/// <summary>One prompt-facing cast line: the speaker name, gender, and optional proper aliases.</summary>
public sealed record StageOneCastSpeaker(
    string Name,
    string Gender,
    IReadOnlyList<string> Aliases,
    bool Viewpoint = false);

/// <summary>The known, recent, and scene cast blocks sent with one Stage 1 request.</summary>
public sealed record StageOneCastContext(
    IReadOnlyList<StageOneCastSpeaker> KnownCast,
    IReadOnlyList<StageOneCastSpeaker> RecentCast,
    IReadOnlyList<StageOneCastSpeaker> SceneCast);

/// <summary>One declared speaker with at least one assignment in one successful block reply.</summary>
internal sealed record StageOneCastActor(
    int BlockIndex,
    int SpineIndex,
    string Name,
    string Gender,
    IReadOnlyList<string> Aliases,
    int PassageCount,
    int FirstSentenceIndex,
    int LastSentenceIndex,
    bool Proper = true,
    bool Viewpoint = false);

/// <summary>One chapter's planned blocks and wave outcome, used to build the next recent cast.</summary>
internal sealed record StageOneChapterCast(
    int SpineIndex,
    IReadOnlyList<ChapterBlock> Blocks,
    IReadOnlyDictionary<int, StageOneResult> Replies,
    IReadOnlySet<int> Failed);

/// <summary>
/// The cast facts for Stage 1: active speakers from one block reply, the cumulative known cast,
/// the previous wave's recent cast, and the previous sub-block's scene cast. Wave-level
/// construction runs after the barrier, so it never depends on request completion order.
/// </summary>
internal static class StageOneCast
{
    internal const int MaxKnownCast = 40;
    internal const int MaxKnownAliases = 3;
    internal const int MaxRecentCast = 5;
    internal const int MaxSceneCast = 8;

    /// <summary>
    /// Returns the declared speakers that own at least one keyed assignment in the block, ordered
    /// by their last assigned sentence descending, then their first assigned sentence ascending.
    /// U, omitted, and undeclared codes are not active. Aliases are cleaned against the block.
    /// </summary>
    internal static IReadOnlyList<StageOneCastActor> ActiveSpeakers(
        ChapterBlock block,
        StageOneResult reply)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(reply);

        List<StageOneSpeaker> declared = [];
        Dictionary<string, StageOneSpeaker> byId = new(StringComparer.Ordinal);
        foreach (StageOneSpeaker speaker in reply.Speakers)
        {
            if (byId.TryAdd(speaker.Id, speaker))
            {
                declared.Add(speaker);
            }
        }

        Dictionary<string, (int First, int Last, int Count)> spans = new(StringComparer.Ordinal);
        for (int offset = 0; offset < block.Sentences.Count; offset++)
        {
            KeyedSentence sentence = block.Sentences[offset];
            if (sentence.Key is null
                || !reply.Assignments.TryGetValue(sentence.Key, out string? code)
                || !byId.ContainsKey(code))
            {
                continue;
            }

            int absolute = block.SentenceStartIndex + offset;
            if (spans.TryGetValue(code, out (int First, int Last, int Count) current))
            {
                spans[code] = (current.First, absolute, current.Count + 1);
            }
            else
            {
                spans[code] = (absolute, absolute, 1);
            }
        }

        List<StageOneCastActor> actors = [];
        foreach (StageOneSpeaker speaker in declared)
        {
            if (!spans.TryGetValue(speaker.Id, out (int First, int Last, int Count) span))
            {
                continue;
            }

            actors.Add(new StageOneCastActor(
                block.BlockIndex,
                block.SpineIndex,
                speaker.Name,
                speaker.Gender,
                StageOneProjection.CleanAliases(speaker, declared),
                span.Count,
                span.First,
                span.Last,
                speaker.Proper ?? true,
                speaker.Viewpoint));
        }

        actors.Sort((left, right) =>
        {
            int byLast = right.LastSentenceIndex.CompareTo(left.LastSentenceIndex);
            if (byLast != 0)
            {
                return byLast;
            }

            int byFirst = left.FirstSentenceIndex.CompareTo(right.FirstSentenceIndex);
            return byFirst != 0 ? byFirst : string.CompareOrdinal(left.Name, right.Name);
        });
        return actors;
    }

    /// <summary>
    /// Builds the cumulative known cast from every completed wave. Proper names are grouped
    /// case-insensitively, ranked by distinct block count then passage count then name, and capped
    /// at 40.
    /// Each line carries the most common proper aliases, up to 3, and the gender with the most
    /// passages, breaking ties by the earliest reading-order occurrence.
    /// </summary>
    internal static IReadOnlyList<StageOneCastSpeaker> BuildKnownCast(
        IEnumerable<StageOneCastActor> actors)
    {
        ArgumentNullException.ThrowIfNull(actors);

        Dictionary<string, KnownCastGroup> groups = new(StringComparer.OrdinalIgnoreCase);
        int aliasOrder = 0;
        foreach (StageOneCastActor actor in actors)
        {
            string name = actor.Name.Trim();
            if (!actor.Proper
                || !StageOneProjection.IsProperName(name)
                || StageOneProjection.IsSystemLabel(name)
                || StageOneProjection.IsProtagonist(name))
            {
                continue;
            }

            if (!groups.TryGetValue(name, out KnownCastGroup? group))
            {
                group = new KnownCastGroup(name);
                groups[name] = group;
            }

            group.Blocks.Add(actor.BlockIndex);
            group.PassageCount += actor.PassageCount;
            if (actor.Viewpoint)
            {
                group.ViewpointPassages += actor.PassageCount;
            }
            GenderStat gender = group.GenderFor(actor.Gender);
            gender.Passages += actor.PassageCount;
            if (actor.SpineIndex < gender.FirstSpine
                || (actor.SpineIndex == gender.FirstSpine
                    && (actor.BlockIndex < gender.FirstBlock
                        || (actor.BlockIndex == gender.FirstBlock
                            && actor.FirstSentenceIndex < gender.FirstSentence))))
            {
                gender.FirstSpine = actor.SpineIndex;
                gender.FirstBlock = actor.BlockIndex;
                gender.FirstSentence = actor.FirstSentenceIndex;
            }

            foreach (string rawAlias in actor.Aliases)
            {
                string alias = rawAlias.Trim();
                if (alias.Length == 0
                    || string.Equals(alias, name, StringComparison.OrdinalIgnoreCase)
                    || !StageOneProjection.IsProperName(alias))
                {
                    continue;
                }

                if (!group.Aliases.TryGetValue(alias, out AliasStat? stat))
                {
                    stat = new AliasStat(alias, aliasOrder++);
                    group.Aliases[alias] = stat;
                }

                stat.Count++;
            }
        }

        return [.. groups.Values
            .OrderByDescending(group => group.Blocks.Count)
            .ThenByDescending(group => group.PassageCount)
            .ThenBy(group => group.Name, StringComparer.Ordinal)
            .Take(MaxKnownCast)
            .Select(group => new StageOneCastSpeaker(
                group.Name,
                group.ElectedGender(),
                [.. group.Aliases.Values
                    .OrderByDescending(alias => alias.Count)
                    .ThenBy(alias => alias.FirstSeen)
                    .ThenBy(alias => alias.Text, StringComparer.Ordinal)
                    .Take(MaxKnownAliases)
                    .Select(alias => alias.Text)],
                group.ViewpointPassages > 0 && group.ViewpointPassages * 2 >= group.PassageCount))];
    }

    /// <summary>
    /// Builds the previous wave's recent cast. Chapters scan from the highest spine index down,
    /// skipping chapters with no keyed lines, a failed block, or no usable proper-name speaker.
    /// Each chapter scans its blocks from the last one backward and returns the first block with
    /// active proper-name, non-protagonist, non-system speakers, capped at 5. An empty result
    /// omits the cast.
    /// </summary>
    internal static IReadOnlyList<StageOneCastSpeaker> BuildRecentCast(
        IReadOnlyList<StageOneChapterCast> chapters)
    {
        ArgumentNullException.ThrowIfNull(chapters);

        foreach (StageOneChapterCast chapter in chapters.OrderByDescending(chapter => chapter.SpineIndex))
        {
            if (chapter.Failed.Count > 0)
            {
                continue;
            }

            for (int index = chapter.Blocks.Count - 1; index >= 0; index--)
            {
                ChapterBlock block = chapter.Blocks[index];
                if (!block.Sentences.Any(sentence => sentence.Key is not null)
                    || !chapter.Replies.TryGetValue(block.BlockIndex, out StageOneResult? reply))
                {
                    continue;
                }

                List<StageOneCastSpeaker> speakers = [.. ActiveSpeakers(block, reply)
                    .Where(actor => actor.Proper
                        && !StageOneProjection.IsSystemLabel(actor.Name)
                        && !StageOneProjection.IsProtagonist(actor.Name)
                        && StageOneProjection.IsProperName(actor.Name))
                    .Take(MaxRecentCast)
                    .Select(actor => new StageOneCastSpeaker(actor.Name.Trim(), actor.Gender, [], actor.Viewpoint))];
                if (speakers.Count > 0)
                {
                    return speakers;
                }
            }
        }

        return [];
    }

    /// <summary>
    /// Builds the scene cast for a later sub-block from the immediately preceding sub-block of
    /// the same chapter. A missing, failed, or keyless previous block yields no cast. Active
    /// speakers are filtered only for system labels, because a bare role and the protagonist can
    /// continue speaking across the seam; the result is capped at 8 and carries names and genders.
    /// </summary>
    internal static IReadOnlyList<StageOneCastSpeaker> BuildSceneCast(
        ChapterBlock? previousBlock,
        IReadOnlyDictionary<int, StageOneResult> replies)
    {
        ArgumentNullException.ThrowIfNull(replies);
        if (previousBlock is null
            || !previousBlock.Sentences.Any(sentence => sentence.Key is not null)
            || !replies.TryGetValue(previousBlock.BlockIndex, out StageOneResult? reply))
        {
            return [];
        }

        return [.. ActiveSpeakers(previousBlock, reply)
            .Where(actor => !StageOneProjection.IsSystemLabel(actor.Name))
            .Take(MaxSceneCast)
            .Select(actor => new StageOneCastSpeaker(actor.Name.Trim(), actor.Gender, [], actor.Viewpoint))];
    }

    private sealed class KnownCastGroup(string name)
    {
        public string Name { get; } = name;

        public HashSet<int> Blocks { get; } = [];

        public int PassageCount { get; set; }

        public int ViewpointPassages { get; set; }

        public Dictionary<string, GenderStat> Genders { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, AliasStat> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);

        public GenderStat GenderFor(string gender)
        {
            if (!Genders.TryGetValue(gender, out GenderStat? stat))
            {
                stat = new GenderStat();
                Genders[gender] = stat;
            }

            return stat;
        }

        public string ElectedGender() => Genders
            .OrderByDescending(entry => entry.Value.Passages)
            .ThenBy(entry => entry.Value.FirstSpine)
            .ThenBy(entry => entry.Value.FirstBlock)
            .ThenBy(entry => entry.Value.FirstSentence)
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .First()
            .Key;
    }

    private sealed class GenderStat
    {
        public int Passages { get; set; }

        public int FirstSpine { get; set; } = int.MaxValue;

        public int FirstBlock { get; set; } = int.MaxValue;

        public int FirstSentence { get; set; } = int.MaxValue;
    }

    private sealed class AliasStat(string text, int firstSeen)
    {
        public string Text { get; } = text;

        public int FirstSeen { get; } = firstSeen;

        public int Count { get; set; }
    }
}
