using StoneText.App.ViewModels;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// Clip review state: an unkept default, the one golden star, verbatim transcript edits.
/// </summary>
public sealed class ClipReviewStateTests
{
    private static ReferenceClip C(int i) => new(i, i * 6.0, 6.0, $"clip {i}");

    private static List<ReferenceClip> Clips(int n) => Enumerable.Range(0, n).Select(C).ToList();

    private static VoiceClipReview ReviewOf(int n)
    {
        var review = new VoiceClipReview();
        review.SetClips(Clips(n));
        return review;
    }

    [Fact]
    public void SetClips_leaves_every_row_unkept_without_a_star()
    {
        VoiceClipReview review = ReviewOf(35);

        Assert.Equal(0, review.KeptCount);
        Assert.All(review.Rows, row => Assert.False(row.IsKept));
        Assert.False(review.HasGolden);
    }

    [Fact]
    public void Keeping_the_first_row_stars_it()
    {
        VoiceClipReview review = ReviewOf(5);

        review.SetKeep(0, true);

        Assert.Equal(1, review.KeptCount);
        Assert.True(review.HasGolden);
        Assert.Single(review.Rows, row => row.IsGolden);
        Assert.True(review.Rows[0].IsGolden);
    }

    [Fact]
    public void SetClips_empty_has_no_counts()
    {
        VoiceClipReview review = ReviewOf(0);

        Assert.Empty(review.Rows);
        Assert.Equal(0, review.KeptCount);
        Assert.False(review.HasGolden);
    }

    [Fact]
    public void Unkeeping_the_golden_row_moves_the_star_to_the_first_kept()
    {
        VoiceClipReview review = ReviewOf(3);
        review.SetKeep(0, true);
        review.SetKeep(1, true);
        review.SetKeep(2, true);

        review.SetKeep(0, false);

        Assert.Equal(2, review.KeptCount);
        Assert.False(review.Rows[0].IsGolden);
        Assert.True(review.Rows[1].IsGolden);
        Assert.Single(review.Rows, row => row.IsGolden);
    }

    [Fact]
    public void Unkeeping_every_row_clears_the_star()
    {
        VoiceClipReview review = ReviewOf(2);
        review.SetKeep(0, true);

        review.SetKeep(0, false);

        Assert.Equal(0, review.KeptCount);
        Assert.False(review.HasGolden);
    }

    [Fact]
    public void SetGolden_moves_the_one_star_and_keeps_that_row()
    {
        VoiceClipReview review = ReviewOf(35);

        review.SetGolden(33);

        Assert.Single(review.Rows, row => row.IsGolden);
        Assert.True(review.Rows[33].IsGolden);
        Assert.True(review.Rows[33].IsKept);
        Assert.Equal(1, review.KeptCount);
    }

    [Fact]
    public void EditTranscript_commits_text_verbatim()
    {
        VoiceClipReview review = ReviewOf(3);

        review.EditTranscript(1, "edited, with punctuation!");

        Assert.Equal("edited, with punctuation!", review.Rows[1].Transcript);
        Assert.Equal("clip 0", review.Rows[0].Transcript);
        Assert.Equal(0, review.KeptCount);
    }

    [Fact]
    public void Five_hundred_rows_stay_a_plain_in_memory_list()
    {
        VoiceClipReview review = ReviewOf(500);

        Assert.Equal(500, review.Rows.Count);
        Assert.Equal(0, review.KeptCount);
        Assert.False(review.HasGolden);
        review.EditTranscript(499, "tail edit");
        Assert.Equal("tail edit", review.Rows[499].Transcript);
    }
}
