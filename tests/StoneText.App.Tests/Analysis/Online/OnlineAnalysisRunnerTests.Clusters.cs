using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// Deterministic exact-name folding and the final cluster projection: nearby exact names fold,
/// gender and same-block guards keep speakers apart, and election, aliases, suffixes, samples,
/// spans, ids, and gender tags stay aligned.
/// </summary>
public sealed partial class OnlineAnalysisRunnerTests
{
    [Fact]
    public async Task Same_name_in_chapters_two_apart_folds_into_one_row()
    {
        const string firstLine = "\"One,\" said Mara.";
        const string secondLine = "\"Two,\" said Mara.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, firstLine), new Chapter(2, secondLine)], Options(wire.AppDirectory));

        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal("Mara", mara.DisplayName);
        Assert.Equal(2, mara.PassageCount);
        Assert.Equal(
            ["\"One,\"", "\"Two,\""],
            SpanTexts(new Dictionary<int, string> { [0] = firstLine, [2] = secondLine }, mara.Spans));
    }

    [Fact]
    public async Task Same_name_in_distant_chapters_stays_separate()
    {
        const string firstLine = "\"One,\" said Mara.";
        const string secondLine = "\"Two,\" said Mara.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, firstLine), new Chapter(3, secondLine)], Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview first = result.Characters.Single(character => character.DisplayName == "Mara (ch. 1)");
        CharacterReview second = result.Characters.Single(character => character.DisplayName == "Mara (ch. 4)");
        Assert.NotEqual(first.CharacterId, second.CharacterId);
        Assert.Equal(["\"One,\""], SpanTexts(firstLine, first.Spans));
        Assert.Equal(["\"Two,\""], SpanTexts(secondLine, second.Spans));
    }

    [Fact]
    public async Task Unknown_gender_occurrence_is_absorbed_by_reading_order()
    {
        const string firstLine = "\"One,\" said Mara.";
        const string secondLine = "\"Two,\" said Mara.";
        const string thirdLine = "\"Three,\" said Mara.";
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == firstLine)
            ? Reply(
                [new ScriptedSpeaker("S1", "Mara", "male")],
                new Dictionary<string, string> { [KeyFor(lines, firstLine)] = "S1" })
            : lines.Any(line => line.Text == secondLine)
                ? Reply(
                    [new ScriptedSpeaker("S1", "Mara", "unknown")],
                    new Dictionary<string, string> { [KeyFor(lines, secondLine)] = "S1" })
                : Reply(
                    [new ScriptedSpeaker("S1", "Mara", "female")],
                    new Dictionary<string, string> { [KeyFor(lines, thirdLine)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, firstLine), new Chapter(1, secondLine), new Chapter(2, thirdLine)],
                Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview absorbed = result.Characters.Single(
            character => character.DisplayName == "Mara (ch. 1-2)");
        CharacterReview separate = result.Characters.Single(
            character => character.DisplayName == "Mara (ch. 3)");
        Assert.Equal(2, absorbed.PassageCount);
        Assert.Equal(1, separate.PassageCount);
        Assert.Equal("male", absorbed.GenderTagByOriginalId[absorbed.CharacterId]);
        Assert.Equal("female", separate.GenderTagByOriginalId[separate.CharacterId]);
        Assert.Equal(
            ["\"One,\"", "\"Two,\""],
            SpanTexts(
                new Dictionary<int, string> { [0] = firstLine, [1] = secondLine, [2] = thirdLine },
                absorbed.Spans));
        Assert.Equal(["\"Three,\""], SpanTexts(thirdLine, separate.Spans));
    }

    [Fact]
    public async Task Protagonist_occurrences_never_fold()
    {
        const string firstLine = "\"Onward,\" the protagonist said.";
        const string secondLine = "\"Again,\" the protagonist said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Protagonist", "unknown")],
            new Dictionary<string, string> { [OnlyKey(lines)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, firstLine), new Chapter(1, secondLine)], Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview first = result.Characters.Single(
            character => character.DisplayName == "Protagonist (ch. 1)");
        CharacterReview second = result.Characters.Single(
            character => character.DisplayName == "Protagonist (ch. 2)");
        Assert.NotEqual(first.CharacterId, second.CharacterId);
        Assert.Equal(["\"Onward,\""], SpanTexts(firstLine, first.Spans));
        Assert.Equal(["\"Again,\""], SpanTexts(secondLine, second.Spans));
    }

    [Theory]
    [InlineData("Princess")]
    [InlineData("Wizard")]
    public async Task Title_only_and_role_only_names_do_not_fold_across_blocks(string name)
    {
        const string text = "\"One,\" the princess said. \"Two,\" the princess said.";
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", name, "female")],
            lines
                .Where(line => line.Key is not null)
                .ToDictionary(line => line.Key!, _ => "S1")));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text), new Chapter(1, text)], Options(wire.AppDirectory));

        Assert.Equal(
            [name + " (ch. 1)", name + " (ch. 2)"],
            result.Characters.Select(character => character.DisplayName));
    }

    [Fact]
    public async Task Two_bare_guard_speakers_in_one_chapter_get_distinct_occurrence_suffixes()
    {
        const string first = "\"One,\" the guard said.";
        const string second = "\"Two,\" the guard said.";
        const string third = "\"Three,\" the guard said.";
        const string fourth = "\"Four,\" the guard said.";
        string text = string.Join(" ", first, second, third, fourth);
        var wire = new StageOneWire(lines => Reply(
            [
                new ScriptedSpeaker("S1", "Guard", "unknown"),
                new ScriptedSpeaker("S2", "Guard", "unknown"),
            ],
            new Dictionary<string, string>
            {
                [KeyFor(lines, first)] = "S1",
                [KeyFor(lines, second)] = "S1",
                [KeyFor(lines, third)] = "S2",
                [KeyFor(lines, fourth)] = "S2",
            }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync([new Chapter(0, text)], Options(wire.AppDirectory));

        Assert.Equal(2, result.Characters.Count);
        CharacterReview firstGuard = result.Characters.Single(
            character => character.DisplayName == "Guard (ch. 1)");
        CharacterReview secondGuard = result.Characters.Single(
            character => character.DisplayName == "Guard (ch. 1) (#2)");
        Assert.NotEqual(firstGuard.CharacterId, secondGuard.CharacterId);
        Assert.Equal([firstGuard.CharacterId], firstGuard.OriginalIds);
        Assert.Equal([secondGuard.CharacterId], secondGuard.OriginalIds);
        Assert.Equal(2, firstGuard.PassageCount);
        Assert.Equal(2, secondGuard.PassageCount);
        Assert.Equal(["\"One,\"", "\"Two,\""], SpanTexts(text, firstGuard.Spans));
        Assert.Equal(["\"Three,\"", "\"Four,\""], SpanTexts(text, secondGuard.Spans));
    }

    [Fact]
    public void Same_chapter_bare_role_across_sub_blocks_folds_into_one_cluster()
    {
        StageOneOccurrence first = BareRoleOccurrence(1, 0, "Ava's father", "male");
        StageOneOccurrence second = BareRoleOccurrence(1, 1, "Ava's father", "male");

        IReadOnlyList<SpeakerCluster> clusters = SpeakerClusters.Fold([first, second]);

        SpeakerCluster cluster = Assert.Single(clusters);
        Assert.False(cluster.IsFoldable);
        Assert.Equal(2, cluster.Occurrences.Count);
        Assert.Equal(2, cluster.Occurrences.Sum(occurrence => occurrence.SentenceIndices.Count));
        AnalysisResult result = SpeakerClusters.Project(clusters, []);
        CharacterReview row = Assert.Single(result.Characters);
        Assert.Equal("Ava's father (ch. 2)", row.DisplayName);
        Assert.Equal(2, row.PassageCount);
        Assert.Equal(2, row.Spans.Count);
    }

    [Fact]
    public void Same_chapter_bare_role_in_the_same_block_stays_separate()
    {
        StageOneOccurrence first = BareRoleOccurrence(1, 0, "Ava's father", "male");
        StageOneOccurrence second = BareRoleOccurrence(1, 0, "Ava's father", "male");

        IReadOnlyList<SpeakerCluster> clusters = SpeakerClusters.Fold([first, second]);

        Assert.Equal(2, clusters.Count);
        Assert.All(clusters, cluster => Assert.False(cluster.IsFoldable));
    }

    [Fact]
    public void Same_chapter_bare_role_with_conflicting_gender_stays_separate()
    {
        StageOneOccurrence first = BareRoleOccurrence(1, 0, "Ava's father", "male");
        StageOneOccurrence second = BareRoleOccurrence(1, 1, "Ava's father", "female");

        IReadOnlyList<SpeakerCluster> clusters = SpeakerClusters.Fold([first, second]);

        Assert.Equal(2, clusters.Count);
        Assert.All(clusters, cluster => Assert.False(cluster.IsFoldable));
    }

    [Fact]
    public void Cross_chapter_bare_role_stays_separate()
    {
        StageOneOccurrence first = BareRoleOccurrence(0, 0, "Guard", "female");
        StageOneOccurrence second = BareRoleOccurrence(1, 1, "Guard", "female");

        IReadOnlyList<SpeakerCluster> clusters = SpeakerClusters.Fold([first, second]);

        Assert.Equal(2, clusters.Count);
        Assert.All(clusters, cluster => Assert.False(cluster.IsFoldable));
    }

    [Fact]
    public void Protagonist_across_sub_blocks_in_one_chapter_stays_separate()
    {
        StageOneOccurrence first = BareRoleOccurrence(1, 0, "Protagonist", "unknown");
        StageOneOccurrence second = BareRoleOccurrence(1, 1, "Protagonist", "unknown");

        IReadOnlyList<SpeakerCluster> clusters = SpeakerClusters.Fold([first, second]);

        Assert.Equal(2, clusters.Count);
        Assert.All(clusters, cluster => Assert.False(cluster.IsFoldable));
    }

    private static StageOneOccurrence BareRoleOccurrence(
        int spineIndex,
        int blockIndex,
        string name,
        string gender) => new(
            blockIndex,
            spineIndex,
            "S1",
            name,
            [],
            [],
            gender,
            false,
            [0],
            [$"\"Line,\" {name} said."],
            [new SourceSpan(spineIndex, blockIndex * 100, blockIndex * 100 + 10)],
            Proper: false);

    [Fact]
    public async Task Canonical_name_wins_by_passage_count_over_a_digits_variant()
    {
        string[] firstLines =
        [
            "\"One,\" said Mara.",
            "\"Two,\" said Mara.",
            "\"Three,\" said Mara.",
        ];
        const string rareLine = "\"Four,\" said MARA_7.";
        string firstText = string.Join(" ", firstLines);
        var wire = new StageOneWire(lines => lines.Any(line => line.Text == firstLines[0])
            ? Reply(
                [new ScriptedSpeaker("S1", "Mara", "female")],
                firstLines.ToDictionary(
                    sentence => KeyFor(lines, sentence),
                    _ => "S1"))
            : Reply(
                [new ScriptedSpeaker("S1", "MARA_7", "female")],
                new Dictionary<string, string> { [KeyFor(lines, rareLine)] = "S1" }));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, firstText), new Chapter(1, rareLine)],
                Options(wire.AppDirectory));

        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal("Mara", mara.DisplayName);
        Assert.Equal("Mara", mara.CharacterId);
        Assert.Equal(4, mara.PassageCount);
        Assert.Equal([mara.CharacterId], mara.OriginalIds);
    }

    [Fact]
    public async Task Folded_row_keeps_twelve_aliases_in_frequency_then_first_seen_order()
    {
        Chapter[] chapters = Enumerable.Range(0, 4)
            .Select(index => new Chapter(index, ChapterLine(index)))
            .ToArray();
        var wire = new StageOneWire(lines => ChapterIndexOf(lines) switch
        {
            0 => SingleSpeakerReply(lines, "Mara", "female", ["Kora", "Vora", "Rix", "Sela"]),
            1 => SingleSpeakerReply(lines, "Mara", "female", ["Kora", "Tarn", "Nyx", "Juno"]),
            2 => SingleSpeakerReply(lines, "Mara", "female", ["Kora", "Pike", "Rhea", "Orin"]),
            _ => SingleSpeakerReply(lines, "Mara", "female", ["Kora", "Vale", "Wren", "Iris"]),
        });

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(chapters, Options(wire.AppDirectory));

        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal(4, mara.PassageCount);
        Assert.Equal(
            ["Kora", "Vora", "Rix", "Sela", "Tarn", "Nyx", "Juno", "Pike", "Rhea", "Orin", "Vale", "Wren"],
            mara.Aliases);
    }

    [Fact]
    public async Task Folded_row_keeps_samples_spans_counts_ids_and_gender_aligned()
    {
        string[] firstLines = ["\"One,\" said Mara.", "\"Two,\" said Mara."];
        string[] secondLines = ["\"Three,\" said Mara.", "\"Four,\" said Mara."];
        string firstText = string.Join(" ", firstLines);
        string secondText = string.Join(" ", secondLines);
        var wire = new StageOneWire(lines => Reply(
            [new ScriptedSpeaker("S1", "Mara", "female")],
            lines
                .Where(line => line.Key is not null)
                .ToDictionary(line => line.Key!, _ => "S1")));

        AnalysisResult result = await new OnlineAnalysisRunner(wire.ClientFactory)
            .AnalyzeAsync(
                [new Chapter(0, firstText), new Chapter(1, secondText)],
                Options(wire.AppDirectory));

        CharacterReview mara = Assert.Single(result.Characters);
        Assert.Equal("Mara", mara.DisplayName);
        Assert.Equal(4, mara.PassageCount);
        Assert.Equal([firstLines[0], firstLines[1], secondLines[0]], mara.Samples);
        Assert.Equal(
            ["\"One,\"", "\"Two,\"", "\"Three,\"", "\"Four,\""],
            SpanTexts(new Dictionary<int, string> { [0] = firstText, [1] = secondText }, mara.Spans));
        Assert.Equal([mara.CharacterId], mara.OriginalIds);
        Assert.Equal("female", mara.GenderTagByOriginalId[mara.CharacterId]);
    }
    [Fact]
    public void One_stray_bare_flag_does_not_suffix_a_proper_majority()
    {
        var proper = new StageOneOccurrence(
            0, 0, "S1", "Grant", [], [], "male", false, [0, 1], ["a", "b"],
            [new SourceSpan(0, 0, 1), new SourceSpan(0, 2, 3)], Proper: true);
        var stray = new StageOneOccurrence(
            1, 1, "S1", "Grant", [], [], "male", false, [0], ["c"],
            [new SourceSpan(1, 0, 1)], Proper: false);
        var cluster = new SpeakerCluster(0, "grant", isSystem: false, isFoldable: true);
        cluster.Add(proper, 0);
        cluster.Add(stray, 1);

        AnalysisResult result = SpeakerClusters.Project([cluster], []);

        CharacterReview grant = Assert.Single(result.Characters);
        Assert.Equal("Grant", grant.DisplayName);
        Assert.Equal("Grant", grant.CharacterId);
        Assert.Equal(3, grant.PassageCount);
    }

    [Fact]
    public void Any_proper_flag_vetoes_the_model_bare_suffix()
    {
        var proper = new StageOneOccurrence(
            0, 0, "S1", "Grant", [], [], "male", false, [0], ["a"],
            [new SourceSpan(0, 0, 1)], Proper: true);
        var bare = new StageOneOccurrence(
            1, 1, "S1", "Grant", [], [], "male", false, [0], ["b"],
            [new SourceSpan(1, 0, 1)], Proper: false);
        var cluster = new SpeakerCluster(0, "grant", isSystem: false, isFoldable: true);
        cluster.Add(proper, 0);
        cluster.Add(bare, 1);

        AnalysisResult result = SpeakerClusters.Project([cluster], []);

        CharacterReview grant = Assert.Single(result.Characters);
        Assert.Equal("Grant", grant.DisplayName);
        Assert.Equal("Grant", grant.CharacterId);
        Assert.Equal(2, grant.PassageCount);
    }

    [Fact]
    public void System_never_takes_a_chapter_suffix()
    {
        var first = new StageOneOccurrence(
            5, 5, "S1", "System", [], [], "female", false, [0], ["[Alert]"],
            [new SourceSpan(5, 0, 1)], Proper: false);
        var second = new StageOneOccurrence(
            5, 5, "S1", "System", [], [], "female", false, [1], ["[Warning]"],
            [new SourceSpan(5, 2, 3)], Proper: false);
        var cluster = new SpeakerCluster(0, "system", isSystem: true, isFoldable: false);
        cluster.Add(first, 0);
        cluster.Add(second, 1);

        AnalysisResult result = SpeakerClusters.Project([cluster], []);

        CharacterReview system = Assert.Single(result.Characters);
        Assert.Equal("System", system.DisplayName);
        Assert.Equal("System", system.CharacterId);
        Assert.Equal(2, system.PassageCount);
    }

    [Fact]
    public void Consensus_gender_follows_the_passage_majority_and_a_tie_is_unknown()
    {
        var majority = new SpeakerCluster(0, "grant", isSystem: false, isFoldable: true);
        majority.Add(
            new StageOneOccurrence(
                0, 0, "S1", "Grant", [], [], "male", false, [0], ["a"],
                [new SourceSpan(0, 0, 1)], Proper: true),
            0);
        majority.Add(
            new StageOneOccurrence(
                1, 1, "S1", "Grant", [], [], "female", false, [0, 1, 2], ["a", "b", "c"],
                [new SourceSpan(1, 0, 1), new SourceSpan(1, 2, 3), new SourceSpan(1, 4, 5)], Proper: true),
            1);

        AnalysisResult majorityResult = SpeakerClusters.Project([majority], []);
        CharacterReview majorityRow = Assert.Single(majorityResult.Characters);
        Assert.Equal("female", majorityRow.GenderTagByOriginalId[majorityRow.CharacterId]);

        var tied = new SpeakerCluster(0, "grant", isSystem: false, isFoldable: true);
        tied.Add(
            new StageOneOccurrence(
                0, 0, "S1", "Grant", [], [], "male", false, [0, 1], ["a", "b"],
                [new SourceSpan(0, 0, 1), new SourceSpan(0, 2, 3)], Proper: true),
            0);
        tied.Add(
            new StageOneOccurrence(
                1, 1, "S1", "Grant", [], [], "female", false, [0, 1], ["a", "b"],
                [new SourceSpan(1, 0, 1), new SourceSpan(1, 2, 3)], Proper: true),
            1);

        AnalysisResult tiedResult = SpeakerClusters.Project([tied], []);
        CharacterReview tiedRow = Assert.Single(tiedResult.Characters);
        Assert.Equal("unknown", tiedRow.GenderTagByOriginalId[tiedRow.CharacterId]);
    }

    [Fact]
    public void Bare_senior_rank_gets_a_chapter_suffix_even_when_flagged_proper()
    {
        var senior = new StageOneOccurrence(
            0, 0, "S1", "Senior", [], [], "male", false, [0], ["a"],
            [new SourceSpan(0, 0, 1)], Proper: true);
        var cluster = new SpeakerCluster(0, "senior", isSystem: false, isFoldable: true);
        cluster.Add(senior, 0);

        AnalysisResult result = SpeakerClusters.Project([cluster], []);

        CharacterReview row = Assert.Single(result.Characters);
        Assert.Equal("Senior (ch. 1)", row.DisplayName);
    }
}
