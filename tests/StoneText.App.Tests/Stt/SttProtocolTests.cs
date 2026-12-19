using System.Text.Json;
using StoneText.App.Stt;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// The STT protocol seam, proven in-process with no worker: one transcribe request names one
/// chapter audio file, and a done event carries ordered punctuated words with start and end
/// times. Anything else is a named failure, never completion.
/// </summary>
public sealed class SttProtocolTests
{
    [Fact]
    public void Transcribe_request_names_one_chapter_audio_file()
    {
        string line = SttProtocol.TranscribeRequest("corr-1", @"C:\audio\chapter.wav");

        using JsonDocument document = JsonDocument.Parse(line);
        JsonElement root = document.RootElement;
        Assert.Equal(1, root.GetProperty("protocol").GetInt32());
        Assert.Equal("corr-1", root.GetProperty("id").GetString());
        Assert.Equal("transcribe", root.GetProperty("op").GetString());
        Assert.Equal(@"C:\audio\chapter.wav", root.GetProperty("audio").GetString());
    }

    [Fact]
    public void Done_event_round_trips_ordered_punctuated_words()
    {
        string line = JsonSerializer.Serialize(new
        {
            protocol = 1,
            id = "corr-2",
            @event = "done",
            words = new[]
            {
                new { text = "Hello,", start = 0.0, end = 0.42, speaker = "SPEAKER_00" },
                new { text = "world.", start = 0.42, end = 0.9, speaker = "SPEAKER_00" },
            },
        });

        SttProtocol.SttWorkerEvent done = SttProtocol.ParseDone(line);

        Assert.Equal("corr-2", done.Id);
        IReadOnlyList<SttProtocol.SttWord> words = done.DecodedWords();
        Assert.Equal(2, words.Count);
        Assert.Equal("Hello,", words[0].Text);
        Assert.Equal(0.0, words[0].Start);
        Assert.Equal(0.42, words[0].End);
        Assert.Equal("SPEAKER_00", words[0].Speaker);
        Assert.False(words[0].Overlap);
        Assert.Equal("world.", words[1].Text);
        Assert.Equal(0.42, words[1].Start);
        Assert.Equal(0.9, words[1].End);
        Assert.Equal("SPEAKER_00", words[1].Speaker);
    }

    [Fact]
    public void Done_event_decodes_the_overlap_flag_and_defaults_it_false_when_absent()
    {
        const string line = """
            {"protocol":1,"id":"corr-overlap","event":"done","words":[{"text":"both.","start":0.0,"end":0.5,"speaker":"SPEAKER_00","overlap":true},{"text":"clean.","start":0.5,"end":1.0,"speaker":"SPEAKER_00"}]}
            """;

        IReadOnlyList<SttProtocol.SttWord> words = SttProtocol.ParseDone(line).DecodedWords();

        Assert.True(words[0].Overlap);
        Assert.False(words[1].Overlap);
    }

    [Fact]
    public void Transcribe_request_carries_the_batch_size()

    {
        string line = SttProtocol.TranscribeRequest("corr-6", @"C:\audio\chapter.wav", batchSize: 6);

        using JsonDocument document = JsonDocument.Parse(line);
        Assert.Equal(6, document.RootElement.GetProperty("batch_size").GetInt32());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void Transcribe_request_refuses_a_batch_size_outside_the_worker_range(int batchSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SttProtocol.TranscribeRequest("corr-7", @"C:\audio\chapter.wav", batchSize));
    }

    [Fact]
    public void Error_event_carries_its_named_category()
    {
        string line = JsonSerializer.Serialize(new
        {
            protocol = 1,
            id = "corr-3",
            @event = "error",
            category = "audio_unreadable",
            message = "canned unreadable audio",
        });

        SttProtocol.SttWorkerEvent? parsed = SttProtocol.Parse(line);

        Assert.NotNull(parsed);
        Assert.Equal("audio_unreadable", parsed.Category);
        Assert.Equal("canned unreadable audio", parsed.Message);
    }

    [Fact]
    public void Done_without_words_is_a_malformed_response()
    {
        string line = JsonSerializer.Serialize(new
        {
            protocol = 1,
            id = "corr-4",
            @event = "done",
        });

        SttFailedException failure = Assert.Throws<SttFailedException>(() => SttProtocol.ParseDone(line));

        Assert.Equal(SttFailureKind.MalformedResponse, failure.Kind);
        Assert.Null(failure.Category);
    }

    [Fact]
    public void Done_with_backwards_word_times_is_a_malformed_response()
    {
        string line = JsonSerializer.Serialize(new
        {
            protocol = 1,
            id = "corr-5",
            @event = "done",
            words = new[] { new { text = "Hello.", start = 0.9, end = 0.42 } },
        });

        SttFailedException failure = Assert.Throws<SttFailedException>(() => SttProtocol.ParseDone(line));

        Assert.Equal(SttFailureKind.MalformedResponse, failure.Kind);
        Assert.Null(failure.Category);
    }
}
