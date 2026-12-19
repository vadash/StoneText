using System.Collections.Specialized;
using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Voice;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The Voice transcription-to-review workflow at the view-model seam: accepting a source runs
/// its merge and transcription, packs the speaker-labeled words into ranked groups, and
/// publishes every row unkept with no star. Row play opens the first piece, keep/golden/edit
/// delegate to the grouped review, and every merge, transcription, or empty-result failure is
/// an in-window Voice line. No worker process starts here.
/// </summary>
public sealed class ClipReviewWorkflowTests
{
    private static List<SttProtocol.SttWord> Words(int clips, string speaker = "S", double offset = 0) =>
        Enumerable.Range(0, clips)
            .Select(i => new SttProtocol.SttWord($"clip{i}.", offset + i * 7.0, offset + i * 7.0 + 6.0, speaker))
            .ToList();

    private static VoicePackingSettings OneClipFloor(int topSpeakers = 5, int minClips = 1) =>
        new(800, topSpeakers, minClips, 50);

    private static VoiceViewModel Model(
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>>? transcribe = null,
        SpanPlayer? player = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>>? merge = null,
        VoicePackingSettings? packing = null)
    {
        return new VoiceViewModel(
            transcribe ?? ((_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3))),
            player ?? new SpanPlayer(),
            save,
            merge,
            packing ?? OneClipFloor());
    }

    [Fact]
    public async Task Accepting_a_source_packs_speakers_and_publishes_unkept_rows()
    {
        var words = new List<SttProtocol.SttWord>([.. Words(2, "A"), .. Words(2, "B", 20)]);
        var model = Model(transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.Equal("chapter.mp3", model.VoiceSourcePath);
        Assert.False(model.HasVoiceFailure);
        Assert.Equal(2, model.SpeakerGroups.Count);
        Assert.Equal(["001", "002"], model.SpeakerGroups.Select(group => group.NumberLabel));
        Assert.Equal(["001", "002"], model.SpeakerGroups.Select(group => group.Name));
        Assert.Equal(4, model.ClipRows.Count);
        Assert.Equal([0, 1, 2, 3], model.ClipRows.Select(row => row.Index));
        Assert.Equal(0, model.KeptCount);
        Assert.All(model.ClipRows, row => Assert.False(row.IsKept));
        Assert.False(model.HasGolden);
        Assert.Equal(6.69, model.ClipRows[0].Duration, precision: 6);
        Assert.Equal(20.0, model.ClipRows[2].Start, precision: 6);
    }

    [Fact]
    public async Task Accepting_a_source_notifies_the_bound_lists_through_collection_changes()
    {
        var words = new List<SttProtocol.SttWord>([.. Words(2, "A"), .. Words(2, "B", 20)]);
        var model = Model(transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words));
        var groups = Assert.IsAssignableFrom<INotifyCollectionChanged>(model.SpeakerGroups);
        var rows = Assert.IsAssignableFrom<INotifyCollectionChanged>(model.ClipRows);
        int groupEvents = 0;
        int rowEvents = 0;
        groups.CollectionChanged += (_, _) => groupEvents++;
        rows.CollectionChanged += (_, _) => rowEvents++;

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.Equal(2, model.SpeakerGroups.Count);
        Assert.Equal(4, model.ClipRows.Count);
        Assert.True(groupEvents > 0);
        Assert.True(rowEvents > 0);
    }

    [Fact]
    public async Task Beyond_thirty_rows_publishes_every_row_unkept_with_no_star()
    {
        var model = Model(transcribe: (_, _) =>
            Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(35)));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.Equal(35, model.ClipRows.Count);
        Assert.Equal(0, model.KeptCount);
        Assert.All(model.ClipRows, row => Assert.False(row.IsKept));
        Assert.False(model.HasGolden);
    }

    [Fact]
    public async Task ToggleKeep_false_moves_the_group_star_to_the_first_kept_row()
    {
        var model = Model();
        await model.AcceptForReviewAsync("chapter.mp3");
        model.ToggleVoiceKeepCommand.Execute(0);
        model.ToggleVoiceKeepCommand.Execute(1);

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.False(model.ClipRows[0].IsKept);
        Assert.False(model.ClipRows[0].IsGolden);
        Assert.True(model.ClipRows[1].IsKept);
        Assert.True(model.ClipRows[1].IsGolden);
        Assert.Single(model.ClipRows, row => row.IsGolden);

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.True(model.ClipRows[0].IsKept);
        Assert.False(model.ClipRows[0].IsGolden);
        Assert.True(model.ClipRows[1].IsGolden);
    }

    [Fact]
    public async Task SetGolden_moves_the_group_star_and_keeps_that_row()
    {
        var model = Model(transcribe: (_, _) =>
            Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(35)));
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
        int runs = 0;
        var model = Model(transcribe: (_, _) =>
        {
            runs++;
            return Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3));
        });

        await model.AcceptForReviewAsync("chapter.mp3");
        int callsBefore = runs;

        model.CommitVoiceTranscriptCommand.Execute(new VoiceTranscriptEdit(0, "  edited line  "));

        Assert.Equal("  edited line  ", model.ClipRows[0].Transcript);
        Assert.Equal(callsBefore, runs);
    }

    [Fact]
    public async Task Play_opens_every_piece_span_in_order_and_clears_the_highlight_when_playback_finishes()
    {
        var player = new SpanPlayer();
        var model = Model(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
                [new("alpha,", 0.0, 2.5), new("bravo,", 3.5, 6.0)]),
            player: player);

        await model.AcceptForReviewAsync("chapter.mp3");
        model.PlayVoiceClipCommand.Execute(0);

        (string path, IReadOnlyList<PreviewSpan> spans) = Assert.Single(player.Opens);
        Assert.Equal("chapter.mp3", path);
        Assert.Equal([new PreviewSpan(0, 2.59), new PreviewSpan(3.5, 2.59)], spans);
        Assert.Equal(1, player.PlayCount);
        Assert.True(model.ClipRows[0].IsPlaying);

        player.RaisePlaybackFinished();

        Assert.False(model.ClipRows[0].IsPlaying);

        model.PlayVoiceClipCommand.Execute(0);
        Assert.True(model.ClipRows[0].IsPlaying);
        player.RaiseOpenFailed("the audio device went away.");

        Assert.False(model.ClipRows[0].IsPlaying);
        Assert.Contains("the audio device went away.", model.VoiceFailureText, StringComparison.Ordinal);
        Assert.Single(model.ClipRows);
    }

    [Fact]
    public async Task Play_moves_the_highlight_to_the_last_row_played()
    {
        var player = new SpanPlayer();
        var model = Model(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(2)),
            player: player);

        await model.AcceptForReviewAsync("chapter.mp3");
        model.PlayVoiceClipCommand.Execute(0);
        model.PlayVoiceClipCommand.Execute(1);

        Assert.Equal(2, player.Opens.Count);
        Assert.Equal("chapter.mp3", player.Opens[0].Path);
        Assert.False(model.ClipRows[0].IsPlaying);
        Assert.True(model.ClipRows[1].IsPlaying);
        Assert.Equal(2, player.PlayCount);
    }

    [Fact]
    public async Task Transcription_failure_is_a_voice_line_with_zero_rows()
    {
        var failure = new SttFailedException(
            "STT worker reported an audio failure: boom.",
            SttFailureKind.WorkerReported,
            SttFailureCategory.AudioUnreadable);
        var model = Model(transcribe: (_, _) =>
            Task.FromException<IReadOnlyList<SttProtocol.SttWord>>(failure));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.True(model.HasVoiceFailure);
        Assert.Contains("boom", model.VoiceFailureText, StringComparison.Ordinal);
        Assert.Empty(model.ClipRows);
        Assert.False(model.HasGolden);
    }

    [Fact]
    public async Task Empty_words_are_a_failure_line_not_silence()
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
    public async Task A_new_accept_replaces_the_rows_and_clears_the_old_line()
    {
        var model = Model();
        model.Refuse("old line");

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.False(model.HasVoiceFailure);
        Assert.Equal(3, model.ClipRows.Count);
    }

    [Fact]
    public async Task Hidden_speakers_are_noted_and_do_not_fail_the_review()
    {
        var words = new List<SttProtocol.SttWord>();
        for (int speaker = 0; speaker < 8; speaker++)
            words.AddRange(Words(1, $"s{speaker}"));
        var model = Model(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words),
            packing: OneClipFloor(minClips: 5));

        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.False(model.HasVoiceFailure);
        Assert.Empty(model.ClipRows);
        Assert.True(model.HasHiddenSpeakers);
        Assert.Contains("8", model.HiddenSpeakersNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Multi_file_drop_transcribes_the_merged_pool_and_a_new_drop_replaces_it()
    {
        string firstDirectory = WorkPaths.NewCaseDirectory("voice-merge-first");
        string secondDirectory = WorkPaths.NewCaseDirectory("voice-merge-second");
        Directory.CreateDirectory(firstDirectory);
        Directory.CreateDirectory(secondDirectory);
        string firstMerged = Path.Combine(firstDirectory, "merged.wav");
        string secondMerged = Path.Combine(secondDirectory, "merged.wav");
        File.WriteAllBytes(firstMerged, [0]);
        File.WriteAllBytes(secondMerged, [0]);
        int merges = 0;
        string? transcribed = null;
        var model = Model(
            transcribe: (path, _) =>
            {
                transcribed = path;
                return Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3));
            },
            merge: (paths, _) =>
            {
                merges++;
                string directory = merges == 1 ? firstDirectory : secondDirectory;
                string merged = merges == 1 ? firstMerged : secondMerged;
                return Task.FromResult(new VoiceSourcePool(merged, directory, paths));
            });

        await model.AcceptForReviewAsync(["one.mp3", "two.mp3"]);
        Assert.Equal(firstMerged, transcribed);
        Assert.Equal("one.mp3, two.mp3", model.VoiceSourceName);
        Assert.True(Directory.Exists(firstDirectory));

        await model.AcceptForReviewAsync(["three.mp3", "four.mp3"]);

        Assert.False(Directory.Exists(firstDirectory));
        Assert.Equal(secondMerged, transcribed);
        Assert.True(Directory.Exists(secondDirectory));
        Assert.Equal(3, model.ClipRows.Count);
    }

    [Fact]
    public async Task Leaving_the_voice_screen_discards_the_pool_and_rows()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-leave-discard");
        Directory.CreateDirectory(directory);
        string merged = Path.Combine(directory, "merged.wav");
        File.WriteAllBytes(merged, [0]);
        var workflow = BookWorkflowFixture.Open(
            Path.Combine(WorkPaths.NewCaseDirectory("voice-leave-data"), "data"));
        var model = TestViewModels.MainWindow(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new SpanPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3)),
            merge: (paths, _) => Task.FromResult(new VoiceSourcePool(merged, directory, paths)),
            packing: OneClipFloor());
        model.ShowVoiceCommand.Execute(null);
        await model.Voice.AcceptForReviewAsync(["one.mp3"]);
        Assert.True(Directory.Exists(directory));

        model.ShowSettingsCommand.Execute(null);

        Assert.False(Directory.Exists(directory));
        Assert.False(model.Voice.HasVoiceSource);
        Assert.Empty(model.Voice.ClipRows);
    }

    [Fact]
    public async Task Dropping_a_source_on_the_voice_screen_starts_its_transcription()
    {
        var workflow = BookWorkflowFixture.Open(
            Path.Combine(WorkPaths.NewCaseDirectory("voice-review-drop"), "data"));
        var player = new SpanPlayer();
        var model = TestViewModels.MainWindow(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            player,
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3)),
            packing: OneClipFloor());
        model.ShowVoiceCommand.Execute(null);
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
        var model = TestViewModels.MainWindow(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            player,
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3)),
            packing: OneClipFloor());
        model.ShowVoiceCommand.Execute(null);
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-review-pick-source"), "chapter.wav");
        model.PickVoiceAudioPath = () => path;

        model.VoiceAudioCommand.Execute(null);
        await model.VoiceTranscription;

        Assert.Equal(path, model.Voice.VoiceSourcePath);
        Assert.NotEmpty(model.Voice.ClipRows);
    }

    internal sealed class SpanPlayer : IPreviewPlayer
    {
        public List<(string Path, IReadOnlyList<PreviewSpan> Spans)> Opens { get; } = [];

        public int PlayCount { get; private set; }

        public event Action<string>? OpenFailed;

        public event Action<string, string>? DecodeFailed;

        public event Action? PlaybackFinished;

        public void Open(string path, double start, double duration) =>
            Opens.Add((path, [new PreviewSpan(start, duration)]));

        public void Open(string path, IReadOnlyList<PreviewSpan> spans) =>
            Opens.Add((path, spans.ToArray()));

        void IPreviewPlayer.Open(string path) => Opens.Add((path, []));

        public void Play() => PlayCount++;

        public void Close()
        {
        }

        internal void RaiseOpenFailed(string message) => OpenFailed?.Invoke(message);

        internal void RaiseDecodeFailed(string path, string message) => DecodeFailed?.Invoke(path, message);

        internal void RaisePlaybackFinished() => PlaybackFinished?.Invoke();
    }
}
