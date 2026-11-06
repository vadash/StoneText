using StoneText.App.Stt;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// Clip slicing at the pure seam: ordered words in, chronological clips out.
/// </summary>
public sealed class ClipSlicerTests
{
    private static SttProtocol.SttWord Word(string text, double start, double end) => new(text, start, end);

    private static List<SttProtocol.SttWord> TwoClipWords() => new()
    {
        Word("Hello", 0, 1), Word("world.", 1, 2),
        Word("This", 2, 3), Word("is", 3, 4), Word("a", 4, 5), Word("test.", 5, 6),
        Word("Second", 6, 7), Word("clip", 7, 8), Word("starts", 8, 9),
        Word("here", 9, 10), Word("now", 10, 11), Word("done.", 11, 12),
    };

    [Fact]
    public void Cuts_at_punctuation_with_duration_between_five_and_nine_seconds()
    {
        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(TwoClipWords());

        Assert.Equal(2, clips.Count);
        Assert.Equal(0, clips[0].Index);
        Assert.Equal("Hello world. This is a test.", clips[0].Transcript);
        Assert.Equal(0, clips[0].Start, 3);
        Assert.Equal(6.15, clips[0].Duration, 3);
        Assert.Equal(1, clips[1].Index);
        Assert.Equal("Second clip starts here now done.", clips[1].Transcript);
        Assert.Equal(5.85, clips[1].Start, 3);
        Assert.Equal(6.3, clips[1].Duration, 3);
    }

    [Fact]
    public void Short_fragments_merge_forward_to_the_next_punctuation()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word("Hi.", 0, 2), Word("Yo.", 2, 4), Word("There.", 4, 6),
        };

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal("Hi. Yo. There.", clips[0].Transcript);
    }

    [Fact]
    public void Cut_waits_for_punctuation_past_five_seconds()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word("a", 0, 1), Word("b", 1, 2), Word("c", 2, 3), Word("d", 3, 4),
            Word("e", 4, 5), Word("f", 5, 6), Word("g.", 6, 7),
        };

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal("a b c d e f g.", clips[0].Transcript);
        Assert.Equal(7.15, clips[0].Duration, 3);
    }

    [Fact]
    public void Breathless_span_past_nine_seconds_is_dropped()
    {
        var words = new List<SttProtocol.SttWord>();
        for (int i = 0; i < 12; i++)
            words.Add(Word($"w{i}", i, i + 1));

        Assert.Empty(ClipSlicer.Slice(words));
    }

    [Fact]
    public void Dropped_span_does_not_poison_later_words()
    {
        var words = new List<SttProtocol.SttWord>();
        for (int i = 0; i < 10; i++)
            words.Add(Word($"b{i}", i, i + 1));
        words.Add(Word("Cut.", 10, 11));
        words.Add(Word("Fresh", 12, 13));
        words.Add(Word("start", 13, 14));
        words.Add(Word("here", 14, 15));
        words.Add(Word("at", 15, 16));
        words.Add(Word("last", 16, 17));
        words.Add(Word("line.", 17, 18));

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal("Fresh start here at last line.", clips[0].Transcript);
    }

    [Fact]
    public void Clip_after_a_dropped_span_starts_at_the_next_sentence()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word("This", 0, 1), Word("run", 1, 2), Word("has", 2, 3), Word("no", 3, 4),
            Word("stop", 4, 5), Word("at", 5, 6), Word("all", 6, 7), Word("and", 7, 8),
            Word("keeps", 8, 9), Word("going", 9, 10), Word("past", 10, 11),
            Word("the", 11, 12), Word("limit.", 12, 13),
            Word("Fresh", 13, 14), Word("start", 14, 15), Word("at", 15, 16),
            Word("the", 16, 17), Word("end.", 17, 18),
        };

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal("Fresh start at the end.", clips[0].Transcript);
    }

    [Fact]
    public void Closing_quote_after_a_period_ends_the_sentence()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word("Excuse", 0, 1), Word("me", 1, 2), Word("now", 2, 3), Word("please", 3, 4),
            Word("at", 4, 5), Word("once.\"", 5, 6), Word("Next", 6, 7), Word("line.", 7, 8),
        };

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal("Excuse me now please at once.\"", clips[0].Transcript);
    }

    [Fact]
    public void Semicolon_does_not_cut_a_sentence()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word("This", 0, 1), Word("clause", 1, 2), Word("runs", 2, 3), Word("on;", 3, 4),
            Word("the", 4, 5), Word("sentence", 5, 6), Word("ends", 6, 7), Word("here.", 7, 8),
        };

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal("This clause runs on; the sentence ends here.", clips[0].Transcript);
    }

    [Fact]
    public void Every_clip_ends_on_a_punctuation_word()
    {
        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(TwoClipWords());

        Assert.Equal(2, clips.Count);
        foreach (ReferenceClip clip in clips)
            Assert.True(IsCut(clip.Transcript[^1]), $"Clip {clip.Index} ends mid-word: '{clip.Transcript}'");
    }

    [Fact]
    public void Transcript_joins_word_texts_verbatim_with_single_spaces()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word("Hello,", 0, 1), Word("wide", 1, 2), Word("world", 2, 3),
            Word("of", 3, 4), Word("speech", 4, 5), Word("today.", 5, 6),
        };

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal("Hello, wide world of speech today.", clips[0].Transcript);
    }

    [Fact]
    public void Pad_clamps_start_at_zero()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word("Hello,", 0.05, 1.05), Word("wide", 1.05, 2.05), Word("world", 2.05, 3.05),
            Word("of", 3.05, 4.05), Word("speech", 4.05, 5.05), Word("today.", 5.05, 6.05),
        };

        IReadOnlyList<ReferenceClip> clips = ClipSlicer.Slice(words);

        Assert.Single(clips);
        Assert.Equal(0, clips[0].Start, 3);
        Assert.Equal(6.2, clips[0].Duration, 3);
    }

    [Fact]
    public void Empty_input_yields_zero_clips()
    {
        Assert.Empty(ClipSlicer.Slice(new List<SttProtocol.SttWord>()));
    }

    [Fact]
    public void Whitespace_only_input_yields_zero_clips()
    {
        var words = new List<SttProtocol.SttWord>
        {
            Word(" ", 0, 1), Word("", 1, 2), Word("  ", 2, 3),
        };

        Assert.Empty(ClipSlicer.Slice(words));
    }

    private static bool IsCut(char c) => c == '.' || c == '?' || c == '!' || c == '…';
}
