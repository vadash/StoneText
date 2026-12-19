using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The fixed part-plan policy: the exact 54,000-character formula and its acceptance edges,
/// contiguous chunk groups that never cut a chunk, the command-line budget that splits a group
/// until one FFmpeg spawn fits, empty-speech chapters that produce no part and consume no number,
/// the numeric naming/allocation scheme including >100-part overflow and whole-book widened
/// padding, and the frozen-policy gate.
/// </summary>
public sealed class ChapterPartPlannerTests
{
    [Theory]
    [InlineData(54_000, 30, new[] { 30 })]
    [InlineData(54_001, 31, new[] { 16, 15 })]
    [InlineData(72_000, 40, new[] { 20, 20 })]
    [InlineData(112_500, 63, new[] { 21, 21, 21 })]
    public void Part_count_edges_follow_the_fixed_54k_formula(long characters, int chunks, int[] expectedSizes)
    {
        ConversionSnapshot snapshot = Snapshot(
            [Chapter(0)],
            ChunksAcross(0, chunks, characters));

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Single(plan.Chapters);
        Assert.Equal(expectedSizes, plan.Chapters[0].Parts.Select(part => part.Chunks.Count).ToArray());
        Assert.Equal(expectedSizes.Length, plan.Parts.Count);
        Assert.Equal(characters, plan.Chapters[0].CharacterCount);
    }

    [Fact]
    public void Groups_are_contiguous_cover_every_chunk_once_and_differ_by_at_most_one()
    {
        const int chunkCount = 1_000;
        ConversionSnapshot snapshot = Snapshot(
            [Chapter(0)],
            ChunksAcross(0, chunkCount, 3_000_000));

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        int[] chunks = plan.Parts.SelectMany(part => part.Chunks).Select(chunk => chunk.Index).ToArray();
        Assert.Equal(Enumerable.Range(0, chunkCount), chunks);
        Assert.Equal(56, plan.Parts.Count);
        int shortest = plan.Parts.Min(part => part.Chunks.Count);
        int longest = plan.Parts.Max(part => part.Chunks.Count);
        Assert.Equal(1, longest - shortest);
        for (int index = 1; index < plan.Parts.Count; index++)
        {
            SynthesisChunk previous = plan.Parts[index - 1].Chunks[^1];
            SynthesisChunk next = plan.Parts[index].Chunks[0];
            Assert.Equal(previous.Index + 1, next.Index);
            Assert.Equal(previous.SpineIndex, next.SpineIndex);
        }
    }

    [Fact]
    public void A_chapter_whose_command_line_would_overflow_splits_until_every_part_fits_the_budget()
    {
        SynthesisChunk[] chunks = ChunksAcross(65, 240, 13_993);
        for (int index = 0; index < chunks.Length; index++)
        {
            chunks[index] = chunks[index] with
            {
                Seam = index < 44 ? SeamClass.Paragraph : index < 150 ? SeamClass.Sentence : SeamClass.None,
            };
        }
        ConversionSnapshot snapshot = Snapshot([Chapter(65)], chunks);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Equal([120, 120], plan.Parts.Select(part => part.Chunks.Count).ToArray());
        Assert.Equal(["000100.opus", "000101.opus"], plan.Parts.Select(part => part.FileName).ToArray());
        Assert.Equal([1, 2], plan.Parts.Select(part => part.TrackNumber).ToArray());
        Assert.All(plan.Parts, part => Assert.Equal(2, part.PartCount));
        Assert.Equal(Enumerable.Range(0, 240), plan.Parts.SelectMany(part => part.Chunks).Select(chunk => chunk.Index));
        Assert.All(plan.Parts, part =>
            Assert.True(
                ChapterPartPlanner.EstimatedCommandLineLength(snapshot, part) < ChapterPartPlanner.PlanningCommandLineBudget,
                $"Part {part.FileName} reaches the command-line budget; the spawn-budget test measures the real vector."));
    }

    [Fact]
    public void Only_the_over_budget_chapter_gains_parts_and_the_other_keeps_its_identity()
    {
        SynthesisChunk[] opening = ChunksAcross(0, 30, ChapterPartPlanner.PlanningCharactersPerPart);
        SynthesisChunk[] closing = ChunksAcross(1, 240, 13_993);
        for (int index = 0; index < closing.Length; index++)
        {
            closing[index] = closing[index] with
            {
                Index = opening.Length + index,
                Seam = index < 44 ? SeamClass.Paragraph : index < 150 ? SeamClass.Sentence : SeamClass.None,
            };
        }
        ConversionSnapshot snapshot = Snapshot([Chapter(0), Chapter(1)], [.. opening, .. closing]);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        PlannedPart single = Assert.Single(plan.Chapters[0].Parts);
        Assert.Equal("000100.opus", single.FileName);
        Assert.Equal(0, single.PartIndex);
        Assert.Equal(1, single.PartCount);
        Assert.Equal(1, single.TrackNumber);
        Assert.Equal(opening.Select(chunk => chunk.Index), single.Chunks.Select(chunk => chunk.Index));

        Assert.True(plan.Chapters[1].Parts.Count > 1);
        Assert.Equal(
            Enumerable.Range(200, plan.Chapters[1].Parts.Count),
            plan.Chapters[1].Parts.Select(part => part.FileNumber));
        Assert.All(plan.Chapters[1].Parts, part => Assert.Equal(plan.Chapters[1].Parts.Count, part.PartCount));
        Assert.Equal([2, 3], plan.Chapters[1].Parts.Select(part => part.TrackNumber).ToArray());
        Assert.All(plan.Chapters[1].Parts, part =>
            Assert.True(
                ChapterPartPlanner.EstimatedCommandLineLength(snapshot, part) < ChapterPartPlanner.PlanningCommandLineBudget));
    }

    [Fact]
    public void A_chapter_that_fits_the_command_line_budget_keeps_its_length_groups()
    {
        ConversionSnapshot snapshot = Snapshot([Chapter(0)], ChunksAcross(0, 40, 72_000));

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Equal([20, 20], plan.Parts.Select(part => part.Chunks.Count).ToArray());
        Assert.All(plan.Parts, part =>
            Assert.True(
                ChapterPartPlanner.EstimatedCommandLineLength(snapshot, part) < ChapterPartPlanner.PlanningCommandLineBudget));
    }

    [Theory]
    [InlineData(174, 2)]
    [InlineData(174, 3)]
    [InlineData(63, 3)]
    public void GroupSizes_max_group_is_the_ceiling_and_the_sizes_cover_every_chunk(int chunkCount, int partCount)
    {
        int[] sizes = ChapterPartPlanner.GroupSizes(chunkCount, partCount);

        Assert.Equal(chunkCount, sizes.Sum());
        Assert.Equal(chunkCount / partCount, sizes.Min());
        Assert.Equal((chunkCount + partCount - 1) / partCount, sizes.Max());
    }

    [Fact]
    public void An_oversized_single_chunk_stays_one_intact_part()
    {
        ConversionSnapshot snapshot = Snapshot(
            [Chapter(0)],
            [Chunk(0, 0, 200_000)]);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        PlannedPart part = Assert.Single(plan.Parts);
        Assert.Equal([0], part.Chunks.Select(chunk => chunk.Index).ToArray());
        Assert.Equal("000100", part.FileStem);
    }

    [Fact]
    public void Empty_speech_chapters_produce_no_part_and_consume_no_number()
    {
        ConversionSnapshot snapshot = Snapshot(
            [Chapter(0), Chapter(1), Chapter(2), Chapter(3)],
            [Chunk(0, 1, 100), Chunk(1, 3, 100)]);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Equal([1, 3], plan.Chapters.Select(chapter => chapter.SpineIndex).ToArray());
        Assert.Equal(["000100.opus", "000200.opus"], plan.Parts.Select(part => part.FileName).ToArray());
        Assert.DoesNotContain(plan.Chapters, chapter => chapter.SpineIndex is 0 or 2);
    }

    [Fact]
    public void A_split_chapter_increments_its_parts_and_the_next_chapter_still_starts_at_its_hundred_block()
    {
        ConversionSnapshot snapshot = Snapshot(
            [Chapter(0), Chapter(1)],
            [
                .. ChunksAcross(0, 3, 3 * ChapterPartPlanner.PlanningCharactersPerPart),
                Chunk(3, 1, 100),
            ]);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Equal(["000100.opus", "000101.opus", "000102.opus", "000200.opus"],
            plan.Parts.Select(part => part.FileName).ToArray());
        Assert.Equal([1, 2, 3, 4], plan.Parts.Select(part => part.TrackNumber).ToArray());
        Assert.Equal("000100", plan.Parts[0].FileStem);
    }

    [Fact]
    public void A_chapter_beyond_one_hundred_parts_keeps_incrementing_and_the_next_starts_at_the_next_hundred()
    {
        int partCount = 101;
        ConversionSnapshot snapshot = Snapshot(
            [Chapter(0), Chapter(1)],
            [
                .. ChunksAcross(0, partCount, (long)partCount * ChapterPartPlanner.PlanningCharactersPerPart),
                Chunk(partCount, 1, 100),
            ]);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Equal(partCount + 1, plan.Parts.Count);
        Assert.Equal("000100", plan.Parts[0].FileStem);
        Assert.Equal("000200", plan.Parts[partCount - 1].FileStem);
        Assert.Equal("000300", plan.Parts[^1].FileStem);
        Assert.Equal(plan.Parts.Count, plan.Parts.Select(part => part.FileName).Distinct().Count());
    }

    [Fact]
    public void Padding_widens_the_whole_book_beyond_six_digits_so_lexical_order_stays_numeric()
    {
        const int chapters = 10_000;
        var snapshot = Snapshot(
            Enumerable.Range(0, chapters).Select(Chapter).ToArray(),
            Enumerable.Range(0, chapters).Select(index => Chunk(index, index, 10)).ToArray());

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.Equal(7, plan.NamingWidth);
        Assert.All(plan.Parts, part => Assert.Equal(7, part.FileStem.Length));
        Assert.Equal("0000100", plan.Parts[0].FileStem);
        Assert.Equal("1000000", plan.Parts[^1].FileStem);

        string[] lexical = plan.Parts.Select(part => part.FileStem).OrderBy(stem => stem, StringComparer.Ordinal).ToArray();
        string[] numeric = plan.Parts.OrderBy(part => part.FileNumber).Select(part => part.FileStem).ToArray();
        Assert.Equal(numeric, lexical);
    }

    [Fact]
    public void The_plan_is_independent_of_chunk_input_order()
    {
        SynthesisChunk[] chunks = ChunksAcross(0, 40, 72_000);
        ConversionSnapshot ordered = Snapshot([Chapter(0)], chunks);
        ConversionSnapshot reversed = Snapshot([Chapter(0)], chunks.Reverse().ToArray());

        PartPlan first = ChapterPartPlanner.Plan(ordered);
        PartPlan second = ChapterPartPlanner.Plan(reversed);

        Assert.Equal(
            first.Parts.Select(part => (part.FileName, string.Join(",", part.Chunks.Select(chunk => chunk.Index)))),
            second.Parts.Select(part => (part.FileName, string.Join(",", part.Chunks.Select(chunk => chunk.Index)))));
    }

    [Fact]
    public void GroupSizes_rejects_more_parts_than_chunks()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ChapterPartPlanner.GroupSizes(2, 3));
    }

    [Fact]
    public void The_frozen_policy_gate_rejects_every_out_of_range_value_and_names_it()
    {
        OutputPolicy valid = DefaultPolicy();
        OpusExportPolicy.RequireValid(valid);
        Assert.Equal(
            "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-1500-heading-1200-scene-2000-role-180/numeric-6-100/chain-111111/level-chunk/lufs--17",
            OpusExportPolicy.Identity(valid));

        AssertPolicyRejected(valid with { NominalBitrateBps = 11_999 }, "nominal bitrate");
        AssertPolicyRejected(valid with { NominalBitrateBps = 256_001 }, "nominal bitrate");
        AssertPolicyRejected(valid with { CompressionLevel = -1 }, "compression level");
        AssertPolicyRejected(valid with { CompressionLevel = 11 }, "compression level");
        AssertPolicyRejected(valid with { Container = "mp4" }, "container");
        AssertPolicyRejected(valid with { RateControl = "cbr" }, "rate control");
        AssertPolicyRejected(valid with { Channels = "stereo" }, "channel layout");
        AssertPolicyRejected(valid with { HeadingGapMs = -1 }, "heading gap");
        AssertPolicyRejected(valid with { HeadingGapMs = 10001 }, "heading gap");
        AssertPolicyRejected(valid with { SceneBreakGapMs = -1 }, "scene break gap");
        AssertPolicyRejected(valid with { SceneBreakGapMs = 10001 }, "scene break gap");
        AssertPolicyRejected(valid with { RoleSwitchGapMs = -1 }, "role switch gap");
        AssertPolicyRejected(valid with { RoleSwitchGapMs = 1001 }, "role switch gap");
        AssertPolicyRejected(valid with { NamingScheme = "titled" }, "naming scheme");
        AssertPolicyRejected(valid with { NamingWidth = 5 }, "naming width");
        AssertPolicyRejected(valid with { ChapterStep = 50 }, "chapter step");

        // Boundary values stay valid: the mono wrapper accepts 12,000 and 256,000 bit/s and 0-10.
        OpusExportPolicy.RequireValid(valid with { NominalBitrateBps = 12_000, CompressionLevel = 0 });
        OpusExportPolicy.RequireValid(valid with { NominalBitrateBps = 256_000, CompressionLevel = 10 });
        OpusExportPolicy.RequireValid(
            valid with { HeadingGapMs = 0, SceneBreakGapMs = 10000, RoleSwitchGapMs = 0 });
        OpusExportPolicy.RequireValid(valid with { RoleSwitchGapMs = 1000 });
    }

    [Fact]
    public void The_book_folder_is_the_safe_stem_plus_the_conversion_identity()
    {
        string books = BookOutput.BooksParent(@"C:\DATA");
        Assert.Equal(Path.Combine(@"C:\DATA", "books"), books);
        string directory = BookOutput.DirectoryFor(books, "my book", "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f");
        Assert.Equal(
            Path.Combine(books, "my book--0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f"),
            directory);
        Assert.Equal(
            "books/my book--0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f/000100.opus",
            BookOutput.RelativeAudioPath(Path.GetFileName(directory), "000100.opus"));
        Assert.Throws<InvalidOperationException>(() =>
            BookOutput.FolderName("book", "../escape"));
    }

    private static void AssertPolicyRejected(OutputPolicy policy, string field)
    {
        InvalidOutputPolicyException failure =
            Assert.Throws<InvalidOutputPolicyException>(() => OpusExportPolicy.RequireValid(policy));
        Assert.Contains(field, failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not re-encoded", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    internal static SnapshotChapter Chapter(int spine) => new(spine, $"Chapter {spine}", true);

    internal static SynthesisChunk Chunk(int index, int spine, int characters, char fill = 'a') =>
        new(index, $"chunk-{index:D6}", spine, "narrator", new string(fill, characters), $"sha-{index}");

    /// <summary>Chunks whose texts total exactly the requested character count.</summary>
    internal static SynthesisChunk[] ChunksAcross(int spine, int count, long characters)
    {
        long baseLength = characters / count;
        long remainder = characters % count;
        var chunks = new SynthesisChunk[count];
        for (int index = 0; index < count; index++)
        {
            int length = checked((int)(baseLength + (index < remainder ? 1 : 0)));
            chunks[index] = Chunk(index, spine, length);
        }
        return chunks;
    }

    internal static OutputPolicy DefaultPolicy() => OutputPolicy.Create(48000, 7, 200, 600);

    internal static ConversionSnapshot Snapshot(
        IReadOnlyList<SnapshotChapter> chapters,
        IReadOnlyList<SynthesisChunk> chunks,
        OutputPolicy? policy = null) =>
        new(
            ConversionSnapshot.CurrentSchemaVersion,
            "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f",
            new SnapshotBook("book.epub", "book", "source-sha"),
            new SnapshotRevisions(
                ConversionSnapshot.ExtractionRevision,
                ConversionSnapshot.AnalysisRevision,
                ConversionSnapshot.ModelRevision,
                ConversionSnapshot.ChunkingRevision,
                ConversionSnapshot.CastingRevision,
                ConversionSnapshot.SynthesisProfileRevision,
                "package",
                "runtime"),
            chapters,
            chunks,
            [],
            [],
            0,
            new SnapshotAccents(Us: true, Uk: true, Other: false),
            new SnapshotSynthesis(
                [new SnapshotSynthesisProvider("edge", 2000, EdgeProvider.NativeFormat, null, "package", "runtime")],
                2,
                2,
                false,
                "provider-defaults"),
            policy ?? DefaultPolicy());
}
