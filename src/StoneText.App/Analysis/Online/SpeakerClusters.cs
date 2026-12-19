using System.Globalization;
using System.Text;
using StoneText.App.Analysis;
using StoneText.App.Speech;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// One logical speaker cluster. Deterministic folding collects occurrences that share a
/// normalized proper name, and identical bare roles within one chapter across sub-blocks.
/// The protagonist and each distant exact name keep their own cluster. The occurrence list
/// stays in reading order, and the block/chapter metadata is what grounded linking will
/// need before the final election.
/// </summary>
internal sealed class SpeakerCluster
{
    private readonly List<StageOneOccurrence> _occurrences = [];
    private readonly HashSet<int> _blockIndices = [];
    private readonly Dictionary<VoiceAge, int> _agePassages = [];
    private int _malePassages;
    private int _femalePassages;

    internal SpeakerCluster(int ordinal, string key, bool isSystem, bool isFoldable)
    {
        Ordinal = ordinal;
        Key = key;
        IsSystem = isSystem;
        IsFoldable = isFoldable;
    }

    /// <summary>The reading-order position of the cluster's first occurrence.</summary>
    internal int Ordinal { get; }

    /// <summary>The normalized identity shared by every occurrence in the cluster.</summary>
    internal string Key { get; }

    internal bool IsSystem { get; }

    /// <summary>
    /// True only for proper-name clusters, the only clusters the proper-name path may extend.
    /// Bare-role clusters stay false even when identical bare roles in one chapter fold
    /// together, so they never take the proper-name path and never fold across chapters.
    /// </summary>
    internal bool IsFoldable { get; }

    internal IReadOnlyList<StageOneOccurrence> Occurrences => _occurrences;

    internal IReadOnlySet<int> BlockIndices => _blockIndices;

    internal int FirstChapter { get; private set; } = int.MaxValue;

    internal int LastChapter { get; private set; } = int.MinValue;

    /// <summary>The reading-order position of the cluster's most recent occurrence.</summary>
    internal int LastReadingOrdinal { get; private set; } = -1;

    /// <summary>
    /// The male or female tag carrying more passages across the cluster, else unknown. Tags are
    /// weighted by each occurrence's sentence count, and a strict tie is unknown.
    /// </summary>
    internal string ConsensusGender =>
        _malePassages > _femalePassages ? "male"
        : _femalePassages > _malePassages ? "female"
        : "unknown";

    /// <summary>
    /// The coarse age bucket carrying more passages across the cluster, else unknown. Buckets
    /// are weighted by each occurrence's sentence count like the gender consensus, and a strict
    /// tie for the lead is unknown.
    /// </summary>
    internal string ConsensusAge
    {
        get
        {
            VoiceAge best = VoiceAge.Unknown;
            int bestCount = 0;
            bool tied = false;
            foreach ((VoiceAge bucket, int count) in _agePassages)
            {
                if (count > bestCount)
                {
                    best = bucket;
                    bestCount = count;
                    tied = false;
                }
                else if (count == bestCount && count > 0)
                {
                    tied = true;
                }
            }
            return VoiceAgeText.Word(tied || bestCount == 0 ? VoiceAge.Unknown : best);
        }
    }

    internal void Add(StageOneOccurrence occurrence, int readingOrdinal)
    {
        _occurrences.Add(occurrence);
        _blockIndices.Add(occurrence.BlockIndex);
        FirstChapter = Math.Min(FirstChapter, occurrence.SpineIndex);
        LastChapter = Math.Max(LastChapter, occurrence.SpineIndex);
        LastReadingOrdinal = readingOrdinal;
        if (TryKnownGender(occurrence.Gender, out string known))
        {
            if (known == "male")
            {
                _malePassages += occurrence.SentenceIndices.Count;
            }
            else
            {
                _femalePassages += occurrence.SentenceIndices.Count;
            }
        }
        VoiceAge bucket = VoiceAgeText.Parse(occurrence.Age);
        if (bucket != VoiceAge.Unknown)
        {
            _agePassages[bucket] = _agePassages.GetValueOrDefault(bucket) + occurrence.SentenceIndices.Count;
        }
    }

    private static bool TryKnownGender(string gender, out string known)
    {
        if (string.Equals(gender, "male", StringComparison.OrdinalIgnoreCase))
        {
            known = "male";
            return true;
        }

        if (string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase))
        {
            known = "female";
            return true;
        }

        known = "unknown";
        return false;
    }
}

/// <summary>
/// The deterministic exact-name half of grounded linking and the final Review projection.
/// <see cref="Fold"/> groups local occurrences into clusters without the wire, and
/// <see cref="Project"/> elects a canonical name, caps aliases, disambiguates collisions, and
/// builds the review rows. Grounded LLM linking can sit between the two entry points.
/// </summary>
internal static class SpeakerClusters
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> NoPronouns =
        new Dictionary<string, IReadOnlyDictionary<string, int>>();

    private static readonly IReadOnlyDictionary<string, CastingPreference> NoOverrides =
        new Dictionary<string, CastingPreference>();

    /// <summary>
    /// Folds local occurrences in reading order. Proper names join the nearest preceding
    /// compatible cluster with the same normalized identity when no block is shared, the genders
    /// are compatible, and the chapter gap is at most two. Proper here means both Stage 1 and
    /// the closed-class name check agree. Identical bare roles in one chapter also join the
    /// nearest preceding compatible bare-role cluster with the same normalized identity when
    /// no block is shared and the genders are compatible. The protagonist stays separate, and
    /// bare roles never fold across chapters.
    /// </summary>
    internal static IReadOnlyList<SpeakerCluster> Fold(IReadOnlyList<StageOneOccurrence> occurrences)
    {
        ArgumentNullException.ThrowIfNull(occurrences);

        List<StageOneOccurrence> ordered = [.. occurrences];
        ordered.Sort(CompareReadingOrder);

        List<SpeakerCluster> clusters = new(ordered.Count);
        Dictionary<string, List<SpeakerCluster>> foldableByName = new(StringComparer.Ordinal);
        Dictionary<(int SpineIndex, string Key), List<SpeakerCluster>> bareByChapterAndName = [];
        SpeakerCluster? system = null;
        for (int position = 0; position < ordered.Count; position++)
        {
            StageOneOccurrence occurrence = ordered[position];
            if (StageOneProjection.IsSystemLabel(occurrence.Name))
            {
                system ??= new SpeakerCluster(position, "system", isSystem: true, isFoldable: false);
                system.Add(occurrence, position);
                continue;
            }

            string key = NormalizeName(occurrence.Name);
            bool properName = occurrence.Proper && StageOneProjection.IsProperName(occurrence.Name);
            bool protagonist = StageOneProjection.IsProtagonist(occurrence.Name);
            if (!properName || protagonist)
            {
                SpeakerCluster? fixedTarget = null;
                if (!protagonist
                    && bareByChapterAndName.TryGetValue(
                        (occurrence.SpineIndex, key),
                        out List<SpeakerCluster>? bareCandidates))
                {
                    foreach (SpeakerCluster cluster in bareCandidates)
                    {
                        if (cluster.BlockIndices.Contains(occurrence.BlockIndex)
                            || !GendersCompatible(cluster.ConsensusGender, occurrence.Gender))
                        {
                            continue;
                        }

                        if (fixedTarget is null
                            || cluster.LastReadingOrdinal > fixedTarget.LastReadingOrdinal
                            || (cluster.LastReadingOrdinal == fixedTarget.LastReadingOrdinal
                                && cluster.Ordinal < fixedTarget.Ordinal))
                        {
                            fixedTarget = cluster;
                        }
                    }
                }

                if (fixedTarget is null)
                {
                    fixedTarget = new SpeakerCluster(
                        position, key, isSystem: false, isFoldable: false);
                    clusters.Add(fixedTarget);
                    if (!protagonist)
                    {
                        (int SpineIndex, string Key) bareKey = (occurrence.SpineIndex, key);
                        if (!bareByChapterAndName.TryGetValue(
                            bareKey,
                            out List<SpeakerCluster>? newBareCandidates))
                        {
                            newBareCandidates = [];
                            bareByChapterAndName[bareKey] = newBareCandidates;
                        }

                        newBareCandidates.Add(fixedTarget);
                    }
                }

                fixedTarget.Add(occurrence, position);
                continue;
            }

            foldableByName.TryGetValue(key, out List<SpeakerCluster>? candidates);
            SpeakerCluster? target = null;
            if (candidates is not null)
            {
                foreach (SpeakerCluster cluster in candidates)
                {
                    if (!CanFold(cluster, occurrence))
                    {
                        continue;
                    }

                    if (target is null
                        || cluster.LastReadingOrdinal > target.LastReadingOrdinal
                        || (cluster.LastReadingOrdinal == target.LastReadingOrdinal
                            && cluster.Ordinal < target.Ordinal))
                    {
                        target = cluster;
                    }
                }
            }

            if (target is null)
            {
                target = new SpeakerCluster(position, key, isSystem: false, isFoldable: true);
                if (candidates is null)
                {
                    candidates = [];
                    foldableByName[key] = candidates;
                }

                candidates.Add(target);
                clusters.Add(target);
            }

            target.Add(occurrence, position);
        }

        if (system is not null)
        {
            clusters.Add(system);
        }

        clusters.Sort((left, right) => left.Ordinal.CompareTo(right.Ordinal));
        return clusters;
    }

    /// <summary>
    /// Projects clusters into review rows: elects the canonical name, suffixes duplicate and
    /// same-chapter names, caps the merged aliases at twelve, and keeps samples, spans, passage
    /// counts, original ids, and gender tags aligned. Zero rows remains a visible run failure.
    /// </summary>
    internal static AnalysisResult Project(
        IReadOnlyList<SpeakerCluster> clusters,
        IReadOnlyList<SourceSpan> unknownSpans,
        IReadOnlyList<FailedAnalysisBlock>? failedBlocks = null,
        int firstKeyedBlock = 0)
    {
        ArgumentNullException.ThrowIfNull(clusters);
        ArgumentNullException.ThrowIfNull(unknownSpans);

        List<SpeakerCluster> ordered = [.. clusters.OrderBy(cluster => cluster.Ordinal)];
        List<RowDraft> drafts = new(ordered.Count);
        foreach (SpeakerCluster cluster in ordered)
        {
            if (cluster.Occurrences.Count == 0)
            {
                continue;
            }

            string electedName = cluster.IsSystem ? "System" : ElectName(cluster);
            drafts.Add(new RowDraft(cluster, electedName));
        }

        ApplyChapterSuffixes(drafts);
        ApplyOccurrenceSuffixes(drafts);

        List<CharacterReview> rows = new(drafts.Count);
        foreach (RowDraft draft in drafts)
        {
            SpeakerCluster cluster = draft.Cluster;
            string characterId = draft.CharacterId;
            string gender = cluster.IsSystem ? "unknown" : cluster.ConsensusGender;
            string age = cluster.IsSystem ? "unknown" : cluster.ConsensusAge;
            rows.Add(new CharacterReview(
                characterId,
                draft.DisplayName,
                cluster.Occurrences.Sum(occurrence => occurrence.SentenceIndices.Count),
                BuildAliases(cluster, draft.ElectedName),
                [.. cluster.Occurrences.SelectMany(occurrence => occurrence.Texts).Take(3)],
                BuildSpans(cluster),
                [characterId],
                NoPronouns,
                new Dictionary<string, string>(StringComparer.Ordinal) { [characterId] = gender },
                NoOverrides,
                new Dictionary<string, string>(StringComparer.Ordinal) { [characterId] = age }));
        }

        if (rows.Count == 0)
        {
            int firstBlock = FirstBlock(clusters, failedBlocks, firstKeyedBlock);
            throw new AnalysisFailedException(
                "Online analysis attributed no keyed sentence to any declared speaker starting at 'stage1/block-"
                    + firstBlock
                    + "'.",
                AnalysisFailureKind.WorkerReported);
        }

        return AnalysisResult.FromRows(rows, unknownSpans, failedBlocks: failedBlocks);
    }

    private static bool CanFold(
        SpeakerCluster cluster,
        StageOneOccurrence occurrence)
    {
        if (!cluster.IsFoldable || cluster.BlockIndices.Contains(occurrence.BlockIndex))
        {
            return false;
        }

        if (!GendersCompatible(cluster.ConsensusGender, occurrence.Gender))
        {
            return false;
        }

        return ChapterGap(cluster, occurrence.SpineIndex) <= 2;
    }

    internal static bool GendersCompatible(string left, string right)
    {
        if (string.Equals(left, "unknown", StringComparison.OrdinalIgnoreCase)
            || string.Equals(right, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    internal static int ChapterGap(SpeakerCluster cluster, int chapter)
    {
        if (chapter < cluster.FirstChapter)
        {
            return cluster.FirstChapter - chapter;
        }

        return chapter > cluster.LastChapter ? chapter - cluster.LastChapter : 0;
    }

    internal static int ChapterGap(SpeakerCluster left, SpeakerCluster right)
    {
        if (left.LastChapter < right.FirstChapter)
        {
            return right.FirstChapter - left.LastChapter;
        }

        return right.LastChapter < left.FirstChapter ? left.FirstChapter - right.LastChapter : 0;
    }

    internal static int CompareReadingOrder(StageOneOccurrence left, StageOneOccurrence right)
    {
        int comparison = ReadingKey(left).CompareTo(ReadingKey(right));
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.LocalId, right.LocalId);
    }

    private static (int SpineIndex, int BlockIndex, int SentenceIndex) ReadingKey(
        StageOneOccurrence occurrence)
    {
        int sentence = occurrence.SentenceIndices.Count > 0
            ? occurrence.SentenceIndices[0]
            : int.MaxValue;
        return (occurrence.SpineIndex, occurrence.BlockIndex, sentence);
    }

    internal static string NormalizeName(string name) =>
        StageOneProjection
            .StripTrailingIdSuffix(name.Trim().Normalize(NormalizationForm.FormC))
            .ToLowerInvariant();

    internal static string ElectName(SpeakerCluster cluster)
    {
        Dictionary<string, NameCandidate> candidates = new(StringComparer.Ordinal);
        foreach (StageOneOccurrence occurrence in cluster.Occurrences)
        {
            string name = occurrence.Name.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            if (!candidates.TryGetValue(name, out NameCandidate? candidate))
            {
                candidate = new NameCandidate(name, ReadingKey(occurrence));
                candidates[name] = candidate;
            }

            candidate.Passages += occurrence.SentenceIndices.Count;
        }

        if (candidates.Count == 0)
        {
            return cluster.Occurrences[0].Name.Trim();
        }

        return candidates.Values
            .OrderByDescending(candidate => candidate.IsProper)
            .ThenByDescending(candidate => candidate.Passages)
            .ThenByDescending(candidate => candidate.ProperWords)
            .ThenByDescending(candidate => candidate.CoreLength)
            .ThenBy(candidate => candidate.FirstReading)
            .ThenBy(candidate => candidate.Name, StringComparer.Ordinal)
            .First()
            .Name;
    }

    private static int ProperWordCount(string name)
    {
        int count = 0;
        foreach (string token in StageOneProjection.Tokenize(name))
        {
            if (token.Length == 0
                || StageOneProjection.IsArticle(token)
                || NameBlocklist.IsBlocked(token)
                || NameBlocklist.IsTitleStop(token)
                || NameBlocklist.IsRoleLabel(token))
            {
                continue;
            }

            foreach (char character in token)
            {
                if (char.IsLetter(character) && (char.IsUpper(character) || !char.IsLower(character)))
                {
                    count++;
                    break;
                }
            }
        }

        return count;
    }

    private static int CoreLength(string name)
    {
        int length = 0;
        int kept = 0;
        foreach (string token in StageOneProjection.Tokenize(name))
        {
            if (StageOneProjection.IsArticle(token)
                || NameBlocklist.IsTitleStop(token)
                || NameBlocklist.IsRoleLabel(token))
            {
                continue;
            }

            if (kept > 0)
            {
                length++;
            }

            length += token.Length;
            kept++;
        }

        return kept == 0 ? name.Trim().Length : length;
    }

    private static void ApplyChapterSuffixes(List<RowDraft> drafts)
    {
        Dictionary<string, List<RowDraft>> byElectedName = new(StringComparer.Ordinal);
        foreach (RowDraft draft in drafts)
        {
            if (!byElectedName.TryGetValue(draft.ElectedName, out List<RowDraft>? group))
            {
                group = [];
                byElectedName[draft.ElectedName] = group;
            }

            group.Add(draft);
        }

        foreach (List<RowDraft> group in byElectedName.Values)
        {
            bool collides = group.Count > 1;
            foreach (RowDraft draft in group)
            {
                if (draft.Cluster.IsSystem)
                {
                    continue;
                }

                // A row is model-bare only when Stage 1 flagged every occurrence
                // proper:false; any proper:true evidence (a real name, even on a
                // viewpoint narrator) vetoes the chapter suffix.
                bool modelBare = draft.Cluster.Occurrences.Count > 0
                    && draft.Cluster.Occurrences.All(occurrence => !occurrence.Proper);
                if (!collides && !IsBareRoleName(draft.ElectedName) && !modelBare)
                {
                    continue;
                }

                string suffix = ChapterSuffix(draft.Cluster);
                draft.DisplayName += suffix;
                draft.CharacterId += suffix;
            }
        }
    }

    private static void ApplyOccurrenceSuffixes(List<RowDraft> drafts)
    {
        Dictionary<string, List<RowDraft>> byName = new(StringComparer.Ordinal);
        foreach (RowDraft draft in drafts)
        {
            if (!byName.TryGetValue(draft.CharacterId, out List<RowDraft>? group))
            {
                group = [];
                byName[draft.CharacterId] = group;
            }

            group.Add(draft);
        }

        foreach (List<RowDraft> group in byName.Values)
        {
            if (group.Count < 2)
            {
                continue;
            }

            group.Sort((left, right) => left.Cluster.Ordinal.CompareTo(right.Cluster.Ordinal));
            for (int index = 1; index < group.Count; index++)
            {
                string suffix = " (#"
                    + (index + 1).ToString(CultureInfo.InvariantCulture)
                    + ")";
                group[index].DisplayName += suffix;
                group[index].CharacterId += suffix;
            }
        }
    }

    private static string ChapterSuffix(SpeakerCluster cluster)
    {
        int first = cluster.FirstChapter + 1;
        int last = cluster.LastChapter + 1;
        return first == last
            ? " (ch. " + first.ToString(CultureInfo.InvariantCulture) + ")"
            : " (ch. " + first.ToString(CultureInfo.InvariantCulture)
                + "-" + last.ToString(CultureInfo.InvariantCulture) + ")";
    }

    private static bool IsBareRoleName(string name) =>
        !StageOneProjection.IsProperName(name)
        && !StageOneProjection.IsProtagonist(name)
        && !StageOneProjection.IsSystemLabel(name);

    private static string[] BuildAliases(SpeakerCluster cluster, string electedName)
    {
        Dictionary<string, AliasStat> stats = new(StringComparer.OrdinalIgnoreCase);
        int sequence = 0;
        foreach (StageOneOccurrence occurrence in cluster.Occurrences)
        {
            foreach (string rawAlias in occurrence.CleanedAliases)
            {
                string alias = rawAlias.Trim();
                if (alias.Length == 0
                    || string.Equals(alias, electedName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (stats.TryGetValue(alias, out AliasStat? stat))
                {
                    stat.Count++;
                }
                else
                {
                    stats[alias] = new AliasStat(alias, sequence++);
                }
            }
        }

        return [.. stats.Values
            .OrderByDescending(stat => stat.Count)
            .ThenBy(stat => stat.Sequence)
            .Take(12)
            .Select(stat => stat.Alias)];
    }

    private static SourceSpan[] BuildSpans(SpeakerCluster cluster)
    {
        List<SourceSpan> spans = [.. cluster.Occurrences.SelectMany(occurrence => occurrence.Spans)];
        spans.Sort((left, right) =>
        {
            int comparison = left.SpineIndex.CompareTo(right.SpineIndex);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.CharStart.CompareTo(right.CharStart);
            return comparison != 0 ? comparison : left.CharEnd.CompareTo(right.CharEnd);
        });
        return [.. spans];
    }

    private static int FirstBlock(
        IReadOnlyList<SpeakerCluster> clusters,
        IReadOnlyList<FailedAnalysisBlock>? failedBlocks,
        int firstKeyedBlock)
    {
        int first = firstKeyedBlock;
        foreach (SpeakerCluster cluster in clusters)
        {
            foreach (StageOneOccurrence occurrence in cluster.Occurrences)
            {
                first = Math.Min(first, occurrence.BlockIndex);
            }
        }

        if (failedBlocks is not null)
        {
            foreach (FailedAnalysisBlock block in failedBlocks)
            {
                first = Math.Min(first, block.BlockIndex);
            }
        }

        return first == int.MaxValue ? 0 : first;
    }

    private sealed class RowDraft
    {
        internal RowDraft(SpeakerCluster cluster, string electedName)
        {
            Cluster = cluster;
            ElectedName = electedName;
            DisplayName = electedName;
            CharacterId = electedName;
        }

        internal SpeakerCluster Cluster { get; }

        internal string ElectedName { get; }

        internal string DisplayName { get; set; }

        internal string CharacterId { get; set; }
    }

    private sealed class NameCandidate
    {
        internal NameCandidate(string name, (int SpineIndex, int BlockIndex, int SentenceIndex) firstReading)
        {
            Name = name;
            FirstReading = firstReading;
            IsProper = StageOneProjection.IsProperName(name);
            ProperWords = ProperWordCount(name);
            CoreLength = CoreLength(name);
        }

        internal string Name { get; }

        internal (int SpineIndex, int BlockIndex, int SentenceIndex) FirstReading { get; }

        internal int Passages { get; set; }

        internal bool IsProper { get; }

        internal int ProperWords { get; }

        internal int CoreLength { get; }
    }

    private sealed class AliasStat(string alias, int sequence)
    {
        internal string Alias { get; } = alias;

        internal int Sequence { get; } = sequence;

        internal int Count { get; set; } = 1;
    }
}
