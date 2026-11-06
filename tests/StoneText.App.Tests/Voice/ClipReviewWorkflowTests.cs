using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Voice;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The Voice transcription-to-review workflow at the view-model seam: accepting a source
/// transcribes scripted words, slices them into clips, and publishes the review rows with the
/// first rows pre-kept and the star on the first kept row. Row play opens the source at the row
/// span, keep/golden/edit delegate to the review state, and every transcription or slicing
/// failure is an in-window Voice line. No worker process starts here.
/// </summary>
public sealed class ClipReviewWorkflowTests
{
    private static List<SttProtocol.SttWord> Words(int count, double step = 1.0, double length = 0.8)
    {
        var words = new List<SttProtocol.SttWord>(count);
        for (int i = 0; i < count; i++)
            words.Add(new($"{Word(i)}.", i * step, i * step + length));
        return words;
    }

    private static string Word(int i) => i switch
    {
        0 => "alpha",
        1 => "bravo",
        2 => "charlie",
        3 => "delta",
        4 => "echo",
        5 => "foxtrot",
        6 => "golf",
        _ => $"word{i}",
    };

    private static VoiceViewModel Model(
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>>? transcribe = null,
        Func<IReadOnlyList<SttProtocol.SttWord>, IReadOnlyList<ReferenceClip>>? slice = null,
        SpanPlayer? player = null)
    {
        var model = new VoiceViewModel(
            transcribe ?? ((_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(14))),
            slice ?? ClipSlicer.Slice,
            player ?? new SpanPlayer());
        return model;
    }

    [Fact]
    public async Task Accepting_a_source_transcribes_slices_and_publishes_prekept_rows()
    {
        var words = Words(14);
        var expected = ClipSlicer.Slice(words);
        var model = Model(transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.Equal("chapter.mp3", model.VoiceSourcePath);
        Assert.False(model.HasVoiceFailure);
        Assert.Equal(expected.Count, model.ClipRows.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Index, model.ClipRows[i].Index);
            Assert.Equal(expected[i].Start, model.ClipRows[i].Start, precision: 6);
            Assert.Equal(expected[i].Duration, model.ClipRows[i].Duration, precision: 6);
            Assert.Equal(expected[i].Transcript, model.ClipRows[i].Transcript);
        }
        Assert.All(model.ClipRows, row => Assert.True(row.IsKept));
        Assert.True(model.ClipRows[0].IsGolden);
        Assert.Single(model.ClipRows, row => row.IsGolden);
    }

    [Fact]
    public async Task Beyond_thirty_rows_only_the_first_thirty_arrive_kept_with_golden_first()
    {
        var clips = Enumerable.Range(0, 35)
            .Select(i => new ReferenceClip(i, i * 6.0, 6.0, $"clip {i}"))
            .ToList();
        var model = Model(slice: _ => clips);

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.Equal(35, model.ClipRows.Count);
        Assert.Equal(30, model.KeptCount);
        Assert.All(model.ClipRows.Take(30), row => Assert.True(row.IsKept));
        Assert.All(model.ClipRows.Skip(30), row => Assert.False(row.IsKept));
        Assert.True(model.ClipRows[0].IsGolden);
        Assert.Single(model.ClipRows, row => row.IsGolden);
    }

    [Fact]
    public async Task ToggleKeep_false_moves_the_star_to_the_first_kept_row()
    {
        var clips = Enumerable.Range(0, 3)
            .Select(i => new ReferenceClip(i, i * 6.0, 6.0, $"clip {i}"))
            .ToList();
        var model = Model(slice: _ => clips);

        await model.AcceptForReviewAsync("chapter.mp3");

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.False(model.ClipRows[0].IsKept);
        Assert.False(model.ClipRows[0].IsGolden);
        Assert.True(model.ClipRows[1].IsGolden);
        Assert.Single(model.ClipRows, row => row.IsGolden);

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.True(model.ClipRows[0].IsKept);
    }

    [Fact]
    public async Task SetGolden_moves_the_one_star_and_keeps_that_row()
    {
        var clips = Enumerable.Range(0, 35)
            .Select(i => new ReferenceClip(i, i * 6.0, 6.0, $"clip {i}"))
            .ToList();
        var model = Model(slice: _ => clips);

        await model.AcceptForReviewAsync("chapter.mp3");

        model.SetVoiceGoldenCommand.Execute(33);

        Assert.True(model.ClipRows[33].IsGolden);
        Assert.True(model.ClipRows[33].IsKept);
        Assert.Single(model.ClipRows, row => row.IsGolden);
        Assert.False(model.ClipRows[0].IsGolden);
    }

    [Fact]
    public async Task Transcript_commit_is_verbatim_with_no_retranscribe()
    {
        var words = Words(14);
        int runs = 0;
        var model = Model(transcribe: (_, _) =>
        {
            runs++;
            return Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words);
        });

        await model.AcceptForReviewAsync("chapter.mp3");
        int callsBefore = runs;

        model.CommitVoiceTranscriptCommand.Execute(new VoiceTranscriptEdit(0, "  edited line  "));

        Assert.Equal("  edited line  ", model.ClipRows[0].Transcript);
        Assert.Equal(callsBefore, runs);
    }

    [Fact]
    public async Task Play_opens_the_source_at_the_exact_row_span()
    {
        var clips = new List<ReferenceClip> { new(0, 4.5, 6.0, "alpha. bravo.") };
        var player = new SpanPlayer();
        var model = Model(slice: _ => clips, player: player);

        await model.AcceptForReviewAsync("chapter.mp3");

        model.PlayVoiceClipCommand.Execute(0);

        Assert.Single(player.Opens);
        Assert.Equal("chapter.mp3", player.Opens[0].Path);
        Assert.Equal(4.5, player.Opens[0].Start, precision: 6);
        Assert.Equal(6.0, player.Opens[0].Duration, precision: 6);
        Assert.Equal(1, player.PlayCount);
    }

    [Fact]
    public async Task Transcription_failure_is_a_voice_line_with_zero_rows()
    {
        var failure = new SttFailedException(
            "STT worker reported an audio failure: boom.",
            SttFailureKind.WorkerReported,
            SttFailureCategory.AudioUnreadable);
        var model = Model(transcribe: (_, _) => Task.FromException<IReadOnlyList<SttProtocol.SttWord>>(failure));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.True(model.HasVoiceFailure);
        Assert.Contains("boom", model.VoiceFailureText, StringComparison.Ordinal);
        Assert.Empty(model.ClipRows);
        Assert.False(model.HasGolden);
    }

    [Fact]
    public async Task Empty_words_are_a_slicing_failure_line_not_silence()
    {
        var model = Model(transcribe: (_, _) =>
            Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>([]));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.True(model.HasVoiceFailure);
        Assert.NotEqual("", model.VoiceFailureText);
        Assert.Empty(model.ClipRows);
        Assert.False(model.HasGolden);
    }

    [Fact]
    public async Task Slicing_exception_is_a_voice_line()
    {
        var model = Model(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(14)),
            slice: _ => throw new InvalidOperationException("slicer blew up"));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.True(model.HasVoiceFailure);
        Assert.Contains("slicer blew up", model.VoiceFailureText, StringComparison.Ordinal);
        Assert.Empty(model.ClipRows);
    }

    [Fact]
    public async Task A_new_accept_replaces_the_rows_and_clears_the_old_line()
    {
        var clips = new List<ReferenceClip> { new(0, 0.0, 6.0, "alpha.") };
        var model = Model(slice: _ => clips);
        model.Refuse("old line");

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.False(model.HasVoiceFailure);
        Assert.Single(model.ClipRows);
    }

    [Fact]
    public async Task Dropping_a_source_on_the_voice_screen_starts_its_transcription()
    {
        var workflow = BookWorkflowFixture.Open(
            Path.Combine(WorkPaths.NewCaseDirectory("voice-review-drop"), "data"));
        var player = new SpanPlayer();
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            player,
            TestSettings.Document(workflow.DataRoot));
        model.ShowVoiceCommand.Execute(null);
        var words = Words(14);
        model.ClipTranscriber = (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words);
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-review-drop-source"), "chapter.mp3");

        await model.DropAsync([path]);
        await model.VoiceTranscription;

        Assert.Equal(path, model.Voice.VoiceSourcePath);
        Assert.False(model.Voice.HasVoiceFailure);
        Assert.NotEmpty(model.Voice.ClipRows);
    }

    [Fact]
    public async Task Picked_audio_starts_its_transcription_like_a_drop()
    {
        var workflow = BookWorkflowFixture.Open(
            Path.Combine(WorkPaths.NewCaseDirectory("voice-review-pick"), "data"));
        var player = new SpanPlayer();
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            player,
            TestSettings.Document(workflow.DataRoot));
        model.ShowVoiceCommand.Execute(null);
        var words = Words(14);
        model.ClipTranscriber = (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words);
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-review-pick-source"), "chapter.wav");
        model.PickVoiceAudioPath = () => path;

        model.VoiceAudioCommand.Execute(null);
        await model.VoiceTranscription;

        Assert.Equal(path, model.Voice.VoiceSourcePath);
        Assert.NotEmpty(model.Voice.ClipRows);
    }

    internal sealed class SpanPlayer : IPreviewPlayer
    {
        public List<(string Path, double Start, double Duration)> Opens { get; } = [];

        public int PlayCount { get; private set; }

        public event Action<string>? OpenFailed;

        public event Action<string, string>? DecodeFailed;

        public void Open(string path, double start, double duration) => Opens.Add((path, start, duration));

        void IPreviewPlayer.Open(string path) => Opens.Add((path, 0, 0));

        public void Play() => PlayCount++;

        public void Close()
        {
        }

        internal void RaiseOpenFailed(string message) => OpenFailed?.Invoke(message);

        internal void RaiseDecodeFailed(string path, string message) => DecodeFailed?.Invoke(path, message);
    }
}
