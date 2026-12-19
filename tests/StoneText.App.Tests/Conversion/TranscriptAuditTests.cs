using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The Whisper transcript matcher: normalized token comparison forgives case, punctuation,
/// contractions, numbers-versus-words, and proper-noun near-matches, while a skipped clause or
/// repeated babble fails the chunk. Chunks under eight expected words always pass.
/// </summary>
public sealed class TranscriptAuditTests
{
    [Fact]
    public void Exact_match_ignoring_case_and_punctuation_passes_with_zero_wer()
    {
        TranscriptAuditResult result = TranscriptAudit.Compare(
            "The captain opened the heavy iron gate and waited for the morning patrol to arrive.",
            "the captain opened the heavy iron gate and waited for the morning patrol to arrive");

        Assert.Equal(0.0, result.WordErrorRate);
        Assert.Equal(0.0, result.MissingContentWordFraction);
        Assert.True(result.Passed);
    }

    [Fact]
    public void Contractions_expand_before_comparison_and_pass()
    {
        TranscriptAuditResult result = TranscriptAudit.Compare(
            "I don't think it's ready for the test today.",
            "I do not think it is ready for the test today.");

        Assert.Equal(0.0, result.WordErrorRate);
        Assert.True(result.Passed);
    }

    [Fact]
    public void Digits_and_ordinals_match_their_spoken_words()
    {
        TranscriptAuditResult result = TranscriptAudit.Compare(
            "Chapter 14 had 25 guards waiting outside the gate on the 3rd morning.",
            "Chapter fourteen had twenty five guards waiting outside the gate on the third morning.");

        Assert.Equal(0.0, result.WordErrorRate);
        Assert.True(result.Passed);
    }

    [Fact]
    public void Proper_noun_near_matches_within_edit_distance_two_pass()
    {
        TranscriptAuditResult result = TranscriptAudit.Compare(
            "Commander Kaelen marched toward Vaelor with ten brave soldiers at dawn.",
            "Commander Kalen marched toward Valer with ten brave soldiers at dawn.");

        Assert.Equal(0.0, result.WordErrorRate);
        Assert.True(result.Passed);
    }

    [Fact]
    public void A_skipped_clause_missing_content_words_fails()
    {
        TranscriptAuditResult result = TranscriptAudit.Compare(
            "The captain opened the heavy iron gate and waited quietly for the morning patrol to arrive at the gatehouse.",
            "The captain opened the gate.");

        Assert.True(result.ExpectedWords >= 8);
        Assert.True(result.MissingContentWordFraction > 0.20);
        Assert.False(result.Passed);
    }

    [Fact]
    public void Repeated_phrase_babble_fails_on_word_error_rate()
    {
        TranscriptAuditResult result = TranscriptAudit.Compare(
            "The captain opened the heavy iron gate and waited for the morning patrol to arrive.",
            "The captain opened the heavy iron gate the captain opened the heavy iron gate "
            + "and waited for the morning patrol to arrive again and again.");

        Assert.True(result.WordErrorRate > 0.25);
        Assert.False(result.Passed);
    }

    [Fact]
    public void Short_chunks_always_pass_even_when_the_transcript_differs()
    {
        TranscriptAuditResult result = TranscriptAudit.Compare(
            "Wait, stop right there!",
            "Something entirely different was said here.");

        Assert.True(result.ExpectedWords < 8);
        Assert.True(result.Passed);
    }
}
