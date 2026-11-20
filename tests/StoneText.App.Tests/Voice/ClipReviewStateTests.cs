using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// Grouped clip review state: one group per ranked speaker, an unkept default, the golden star
/// scoped to its group, and verbatim transcript edits.
/// </summary>
public sealed class ClipReviewStateTests
{
    private static VoicePackedClip Clip(string speaker, int index, string transcript) =>
        new(index, [new VoicePiece(speaker, index * 6.0, index * 6.0 + 6.0, transcript)]);

    private static VoicePackingResult Packing(params (string Speaker, string[] Transcripts)[] speakers)
    {
        var groups = new List<VoiceSpeakerGroup>();
        int number = 1;
        foreach ((string speaker, string[] transcripts) in speakers)
        {
            var clips = transcripts
                .Select((transcript, index) => Clip(speaker, index, transcript))
                .ToList();
            groups.Add(new VoiceSpeakerGroup(
                speaker,
                number.ToString("D3"),
                transcripts.Length * 6.0,
                clips));
            number++;
        }
        return new VoicePackingResult(groups, 0, groups.Count);
    }

    private static VoiceClipReview ReviewOf(params (string Speaker, string[] Transcripts)[] speakers)
    {
        var review = new VoiceClipReview();
        review.SetPacking(Packing(speakers));
        return review;
    }

    [Fact]
    public void SetPacking_leaves_every_row_unkept_without_a_star()
    {
        VoiceClipReview review = ReviewOf(("A", ["a0", "a1", "a2"]), ("B", ["b0", "b1"]));

        Assert.Equal(2, review.Groups.Count);
        Assert.Equal(5, review.Rows.Count);
        Assert.Equal(0, review.KeptCount);
        Assert.All(review.Rows, row => Assert.False(row.IsKept));
        Assert.False(review.HasGolden);
        Assert.Equal(["A", "B"], review.Groups.Select(group => group.Speaker));
    }

    [Fact]
    public void Setting_no_groups_has_no_counts()
    {
        var review = new VoiceClipReview();
        review.SetPacking(new VoicePackingResult([], 0, 0));

        Assert.Empty(review.Rows);
        Assert.Empty(review.Groups);
        Assert.Equal(0, review.KeptCount);
        Assert.False(review.HasGolden);
    }

    [Fact]
    public void Keeping_the_first_row_of_a_group_stars_it_within_that_group()
    {
        VoiceClipReview review = ReviewOf(("A", ["a0", "a1"]), ("B", ["b0", "b1"]));

        review.SetKeep(0, true);

        Assert.True(review.Rows[0].IsGolden);
        Assert.Equal(1, review.Groups[0].KeptCount);
        Assert.True(review.Groups[0].HasGolden);
        Assert.False(review.Groups[1].HasGolden);
        Assert.Equal(1, review.GoldenCount);
    }

    [Fact]
    public void Unkeeping_the_golden_row_moves_the_star_to_the_first_kept_row_of_its_group()
    {
        VoiceClipReview review = ReviewOf(("A", ["a0", "a1", "a2"]), ("B", ["b0", "b1"]));
        review.SetKeep(0, true);
        review.SetKeep(1, true);
        review.SetKeep(2, true);

        review.SetKeep(0, false);

        Assert.Equal(2, review.Groups[0].KeptCount);
        Assert.False(review.Rows[0].IsGolden);
        Assert.True(review.Rows[1].IsGolden);
        Assert.Single(review.Groups[0].Rows, row => row.IsGolden);
    }

    [Fact]
    public void Unkeeping_every_row_of_a_group_clears_only_that_groups_star()
    {
        VoiceClipReview review = ReviewOf(("A", ["a0", "a1"]), ("B", ["b0", "b1"]));
        review.SetKeep(0, true);
        review.SetKeep(2, true);

        review.SetKeep(0, false);

        Assert.False(review.Groups[0].HasGolden);
        Assert.True(review.Groups[1].HasGolden);
        Assert.Equal(1, review.GoldenCount);
    }

    [Fact]
    public void SetGolden_moves_the_star_within_one_group_and_keeps_that_row()
    {
        VoiceClipReview review = ReviewOf(("A", ["a0", "a1", "a2"]), ("B", ["b0"]));
        review.SetKeep(0, true);
        review.SetKeep(3, true);

        review.SetGolden(2);

        Assert.True(review.Rows[2].IsGolden);
        Assert.True(review.Rows[2].IsKept);
        Assert.False(review.Rows[0].IsGolden);
        Assert.True(review.Groups[0].HasGolden);
        Assert.True(review.Groups[1].HasGolden);
        Assert.Equal(2, review.GoldenCount);
    }

    [Fact]
    public void EditTranscript_commits_text_verbatim()
    {
        VoiceClipReview review = ReviewOf(("A", ["a0", "a1", "a2"]));

        review.EditTranscript(1, "edited, with punctuation!");

        Assert.Equal("edited, with punctuation!", review.Rows[1].Transcript);
        Assert.Equal("a0", review.Rows[0].Transcript);
        Assert.Equal(0, review.KeptCount);
    }

    [Fact]
    public void Rows_carry_a_unique_flat_index_across_groups()
    {
        VoiceClipReview review = ReviewOf(("A", ["a0", "a1"]), ("B", ["b0"]));

        Assert.Equal([0, 1, 2], review.Rows.Select(row => row.Index));
        Assert.Equal([0, 0, 1], review.Rows.Select(row => row.GroupIndex));
        Assert.Equal(2, review.RowAt(2)!.Index);
        Assert.Null(review.RowAt(3));
    }
}
