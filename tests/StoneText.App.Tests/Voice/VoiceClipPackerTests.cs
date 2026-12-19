using StoneText.App.Stt;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// Piece cutting and clip packing at the pure seam: speaker-labeled words and settings in,
/// ranked speaker groups of 5–9 second clips out. The expected values come from the helper
/// spec, so a change in the arithmetic disagrees with these tests.
/// </summary>
public sealed class VoiceClipPackerTests
{
    private static SttProtocol.SttWord W(
        string text, double start, double end, string? speaker = "S", bool overlap = false) =>
        new(text, start, end, speaker, overlap);

    private static VoicePackingSettings Settings(
        int pauseSplitMs = 800, int topSpeakers = 5, int minClips = 5, int maxClips = 50) =>
        new(pauseSplitMs, topSpeakers, minClips, maxClips);

    [Fact]
    public void Cuts_pieces_on_punctuation_and_packs_a_five_to_nine_second_clip()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("Hello,", 0, 3),
            W("world.", 3, 6),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoiceSpeakerGroup group = Assert.Single(result.Groups);
        VoicePackedClip clip = Assert.Single(group.Clips);
        Assert.Equal(2, clip.Pieces.Count);
        Assert.Equal("Hello, world", clip.Transcript);
        Assert.Equal(6.99, clip.Duration, precision: 6);
        Assert.InRange(clip.Duration, 5.0, 9.0);
    }

    [Theory]
    [InlineData("alpha,")]
    [InlineData("alpha;")]
    [InlineData("alpha:")]
    [InlineData("alpha—")]
    [InlineData("alpha-")]
    [InlineData("\"alpha.\"")]
    public void Every_sentence_punctuation_mark_cuts_a_piece(string first)
    {
        var words = new List<SttProtocol.SttWord>
        {
            W(first, 0, 3),
            W("omega.", 3, 6),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        Assert.Equal(2, Assert.Single(Assert.Single(result.Groups).Clips).Pieces.Count);
    }

    [Fact]
    public void A_pause_over_the_threshold_cuts_a_piece_and_the_threshold_is_tunable()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("alpha", 0, 2.6),
            W("bravo", 3.6, 6.2),
        };

        VoicePackedClip split = Assert.Single(
            Assert.Single(VoiceClipPacker.Pack(words, Settings(pauseSplitMs: 800, minClips: 1)).Groups).Clips);
        VoicePackedClip joined = Assert.Single(
            Assert.Single(VoiceClipPacker.Pack(words, Settings(pauseSplitMs: 1500, minClips: 1)).Groups).Clips);

        Assert.Equal(2, split.Pieces.Count);
        Assert.Single(joined.Pieces);
        Assert.Equal("alpha bravo", joined.Transcript);
    }

    [Fact]
    public void A_span_past_nine_seconds_without_a_stop_is_dropped_and_cutting_resumes_at_the_next_stop()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("a", 0, 2), W("b", 2, 4), W("c", 4, 6), W("d", 6, 8), W("e", 8, 10),
            W("f", 10, 11), W("g.", 11, 12),
            W("next.", 12.5, 18.5),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal("next", clip.Transcript);
    }

    [Fact]
    public void Cutting_resumes_at_the_next_stop_for_the_same_speaker_after_an_interjection()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("a", 0, 3, "001"), W("b", 3, 6, "001"), W("c", 6, 9, "001"), W("d", 9, 12, "001"),
            W("hm.", 12.1, 12.3, "narrator"),
            W("resume.", 12.4, 18.4, "001"),
            W("next.", 19, 25, "001"),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoiceSpeakerGroup group = result.Groups.Single(group => group.Speaker == "001");
        VoicePackedClip clip = Assert.Single(group.Clips);
        Assert.Equal("next", clip.Transcript);
    }

    [Fact]
    public void Interleaved_speakers_pack_one_speakers_scattered_pieces_across_the_other_speaker()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("The", 0, 0.2, "narrator"),
            W("narrator", 0.2, 0.4, "narrator"),
            W("reads.", 0.4, 0.8, "narrator"),
            W("First.", 2.2, 4.2, "001"),
            W("Narrator", 4.3, 4.8, "narrator"),
            W("again.", 4.8, 5.3, "narrator"),
            W("Second.", 6.5, 8.5, "001"),
            W("More", 8.6, 9.1, "narrator"),
            W("narration.", 9.1, 9.6, "narrator"),
            W("Third.", 10.8, 12.8, "001"),
            W("Other", 13, 14, "002"),
            W("speaker", 14, 15, "002"),
            W("line.", 15, 16, "002"),
            W("Keeps", 16, 17, "002"),
            W("talking.", 17, 18, "002"),
            W("Ends.", 18, 19, "002"),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoiceSpeakerGroup first = result.Groups.Single(group => group.Speaker == "001");
        Assert.Equal("001", first.Number);
        Assert.Equal(7.45, first.Clips[0].Duration, precision: 6);
        Assert.Equal("First. Second. Third", first.Clips[0].Transcript);
        Assert.Equal(3, first.Clips[0].Pieces.Count);
        Assert.Equal(2.2, first.Clips[0].Start, precision: 6);
        Assert.DoesNotContain("Narrator", first.Clips[0].Transcript, StringComparison.Ordinal);
        VoiceSpeakerGroup second = result.Groups.Single(group => group.Speaker == "002");
        Assert.Equal("002", second.Number);
    }

    [Fact]
    public void A_short_other_speaker_interjection_never_joins_two_pieces_into_foreign_audio_span()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("First.", 0, 2, "001"),
            W("hm.", 2.1, 2.3, "narrator"),
            W("Second.", 2.4, 4.4, "001"),
            W("Third.", 4.5, 6.5, "001"),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = result.Groups.Single(group => group.Speaker == "001").Clips[0];
        Assert.Equal(3, clip.Pieces.Count);
        Assert.All(clip.Pieces, piece => Assert.Equal("001", piece.Speaker));
        Assert.DoesNotContain("hm", clip.Transcript, StringComparison.Ordinal);
        Assert.Equal(7.45, clip.Duration, precision: 6);
    }

    [Fact]
    public void Short_tail_pieces_below_five_seconds_do_not_become_a_clip()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("two.", 0, 2),
            W("one.", 3, 4),
            W("eight.", 5, 13),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal(8.69, clip.Duration, precision: 6);
        Assert.Equal("eight", clip.Transcript);
    }

    [Fact]
    public void A_rejected_clip_attempt_does_not_consume_its_pieces_for_a_later_clip()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("one.", 0, 2.0),
            W("two.", 2.0, 3.2),
            W("three.", 3.2, 8.0),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal(2, clip.Pieces.Count);
        Assert.Equal(2.0, clip.Pieces[0].Start, precision: 6);
        Assert.Equal(3.2, clip.Pieces[0].End, precision: 6);
        Assert.Equal(3.2, clip.Pieces[1].Start, precision: 6);
        Assert.Equal(8.09, clip.Pieces[1].End, precision: 6);
        Assert.Equal("two. three", clip.Transcript);
        Assert.Equal(6.99, clip.Duration, precision: 6);
    }

    [Fact]
    public void A_single_piece_over_nine_seconds_is_skipped()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("long.", 0, 9.5),
            W("ok.", 10, 16),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal("ok", clip.Transcript);
    }

    [Fact]
    public void Packing_stops_inside_the_band_instead_of_filling_to_nine_seconds()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("long.", 0, 5.5),
            W("tail.", 6, 9),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal("long", clip.Transcript);
        Assert.Equal(6.19, clip.Duration, precision: 6);
    }

    [Fact]
    public void A_lone_interjection_is_dropped_and_never_joins_a_clip()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("clouds.", 0, 3),
            W("Oh,", 3.2, 3.6),
            W("you.", 3.8, 6.8),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));
        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);

        Assert.Equal("clouds. you", clip.Transcript);
        Assert.Equal(7.08, clip.Duration, precision: 6);
    }

    [Fact]
    public void Word_ends_pad_into_silence_so_a_borderline_clip_survives()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("First,", 0, 2.3),
            W("second.", 2.6, 4.9),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));
        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal("First, second", clip.Transcript);
        Assert.Equal(5.68, clip.Duration, precision: 6);
    }

    [Fact]
    public void Piece_transcripts_preserve_casing_and_dashes()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("Well-known", 0, 3),
            W("fact.", 3.5, 6.5),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal("Well-known fact", clip.Transcript);
    }

    [Fact]
    public void Question_marks_survive_normalization_while_periods_do_not()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("Are", 0, 2),
            W("you?", 2.5, 5),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal("Are you?", clip.Transcript);
    }

    [Fact]
    public void Speakers_rank_by_speech_seconds_only_and_number_in_rank_order()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("quiet.", 0, 6, "quiet"),
            W("mid.", 20, 26, "mid"),
            W("mid2.", 27, 33, "mid"),
            W("loud.", 40, 46, "loud"),
            W("loud2.", 47, 53, "loud"),
            W("loud3.", 54, 60, "loud"),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(topSpeakers: 5, minClips: 1));

        Assert.Equal(["loud", "mid", "quiet"], result.Groups.Select(group => group.Speaker));
        Assert.Equal(["001", "002", "003"], result.Groups.Select(group => group.Number));
        Assert.Equal(18, result.Groups[0].SpeechSeconds, precision: 6);
    }

    [Fact]
    public void Top_five_and_minimum_clip_filter_hide_speakers_without_deleting_them()
    {
        var words = new List<SttProtocol.SttWord>();
        for (int speaker = 0; speaker < 8; speaker++)
        {
            words.Add(W($"s{speaker}.", speaker * 10.0, speaker * 10.0 + 6, $"s{speaker}"));
        }
        // The first-ranked speaker gets a second clip, the rest keep one.
        words.Add(W("more.", 100, 106, "s0"));
        words.Add(W("again.", 107, 113, "s0"));

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(topSpeakers: 5, minClips: 2));

        VoiceSpeakerGroup group = Assert.Single(result.Groups);
        Assert.Equal("s0", group.Speaker);
        Assert.Equal("001", group.Number);
        Assert.Equal(3, group.Clips.Count);
        Assert.Equal(7, result.HiddenSpeakers);
        Assert.Equal(8, result.TotalSpeakers);
    }

    [Fact]
    public void A_twenty_speaker_audiobook_shows_the_top_five_with_at_least_five_clips()
    {
        var words = new List<SttProtocol.SttWord>();
        for (int speaker = 0; speaker < 20; speaker++)
            words.AddRange(Enumerable.Range(0, 5)
                .Select(i => W($"s{speaker}i{i}.", i * 7.0, i * 7.0 + 6.0, $"s{speaker}")));

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings());

        Assert.Equal(5, result.Groups.Count);
        Assert.Equal(15, result.HiddenSpeakers);
        Assert.Equal(20, result.TotalSpeakers);
        Assert.All(result.Groups, group => Assert.Equal(5, group.Clips.Count));
        Assert.Equal(["001", "002", "003", "004", "005"], result.Groups.Select(group => group.Number));
    }

    [Fact]
    public void A_speaker_caps_at_fifty_clips_oldest_first()
    {
        var words = new List<SttProtocol.SttWord>();
        for (int i = 0; i < 55; i++)
        {
            words.Add(W($"line{i}.", i * 7.0, i * 7.0 + 6, "S"));
        }

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1, maxClips: 50));

        VoiceSpeakerGroup group = Assert.Single(result.Groups);
        Assert.Equal(50, group.Clips.Count);
        Assert.Equal(0, group.Clips[0].Start, precision: 6);
        Assert.Equal(49 * 7.0, group.Clips[^1].Start, precision: 6);
    }

    [Fact]
    public void Unassigned_words_never_join_a_clip_or_become_a_speaker()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("Alpha.", 0, 3),
            W("noise.", 3, 6, ""),
            W("Gamma.", 6, 9),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        Assert.Equal(1, result.TotalSpeakers);
        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal("Alpha. Gamma", clip.Transcript);
        Assert.DoesNotContain("noise", clip.Transcript, StringComparison.Ordinal);
    }

    [Fact]
    public void Words_without_a_speaker_label_still_pack_as_before()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("Alpha.", 0, 3, null),
            W("Gamma.", 3, 6.5, null),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoiceSpeakerGroup group = Assert.Single(result.Groups);
        Assert.Equal("", group.Speaker);
        Assert.Equal("Alpha. Gamma", Assert.Single(group.Clips).Transcript);
    }

    [Fact]
    public void Normal_pace_clips_rank_before_outlier_pace_clips()
    {
        string normal = new string('n', 90) + ".";
        var words = new List<SttProtocol.SttWord>
        {
            W("short.", 0, 6),
            W(normal, 7, 13),
            W("brief.", 14, 20),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip[] clips = Assert.Single(result.Groups).Clips.ToArray();
        Assert.Equal(3, clips.Length);
        Assert.Equal(normal.TrimEnd('.'), clips[0].Transcript);
        Assert.Equal("short", clips[1].Transcript);
        Assert.Equal("brief", clips[2].Transcript);
        Assert.Equal(6.09, clips[0].SpeechSeconds, precision: 6);
        Assert.InRange(clips[0].CharsPerSecond, 14.7, 14.9);
        Assert.InRange(clips[1].CharsPerSecond, 0.8, 0.85);
    }

    [Fact]
    public void Overlapped_words_are_dropped_and_flush_the_current_piece()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("Alpha", 0, 3),
            W("noise", 3, 4, "S", overlap: true),
            W("Gamma.", 4, 7),
        };

        VoicePackingResult result = VoiceClipPacker.Pack(words, Settings(minClips: 1));

        VoicePackedClip clip = Assert.Single(Assert.Single(result.Groups).Clips);
        Assert.Equal(2, clip.Pieces.Count);
        Assert.Equal("Alpha Gamma", clip.Transcript);
        Assert.DoesNotContain("noise", clip.Transcript, StringComparison.Ordinal);
    }

    [Fact]
    public void Packing_is_deterministic()
    {
        var words = new List<SttProtocol.SttWord>
        {
            W("a.", 0, 3, "A"), W("b.", 3, 6, "B"), W("c.", 6, 10, "A"),
            W("d.", 10, 15, "B"), W("e.", 15, 21, "A"),
        };

        VoicePackingResult first = VoiceClipPacker.Pack(words, Settings());
        VoicePackingResult second = VoiceClipPacker.Pack(words, Settings());

        Assert.Equal(
            first.Groups.Select(group => (group.Speaker, group.Number, group.SpeechSeconds)),
            second.Groups.Select(group => (group.Speaker, group.Number, group.SpeechSeconds)));
        Assert.Equal(
            first.Groups.SelectMany(group => group.Clips).Select(clip => (clip.Start, clip.Duration, clip.Transcript)),
            second.Groups.SelectMany(group => group.Clips).Select(clip => (clip.Start, clip.Duration, clip.Transcript)));
    }
}
