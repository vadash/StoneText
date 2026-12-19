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
/// Voice ingress at the view-model seam: one or more dropped or one picked chapter audio file
/// is held in drop order, every refusal is an in-window Voice line naming the allow-list, and
/// the live book and its lock never move. A cancelled picker changes nothing.
/// </summary>
public sealed class VoiceIngressTests
{
    private static readonly Action<Action> MarshalInline = action => action();
    private static readonly string[] AllowList = ["mp3", "wav", "m4a", "ogg", "flac"];

    private static string NewDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static MainWindowViewModel Model(BookWorkflow workflow)
    {
        var model = TestViewModels.MainWindow(
            workflow,
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
            [
                new("alpha.", 0.0, 0.8),
                new("bravo.", 1.0, 1.8),
                new("charlie.", 2.0, 2.8),
                new("delta.", 3.0, 3.8),
                new("echo.", 4.0, 4.8),
                new("foxtrot.", 5.0, 5.8),
                new("golf.", 6.0, 6.8),
            ]));
        return model;
    }

    private static (MainWindowViewModel Model, BookWorkflow Workflow) VoiceSetup(string label)
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory(label)));
        var model = Model(workflow);
        model.ShowVoiceCommand.Execute(null);
        return (model, workflow);
    }

    private static void AssertVoiceRefusalNamesAllowList(MainWindowViewModel model)
    {
        Assert.True(model.Voice.HasVoiceFailure);
        foreach (string token in AllowList)
            Assert.Contains(token, model.Voice.VoiceFailureText, StringComparison.Ordinal);
        Assert.Equal(AppScreen.Voice, model.ActiveScreen);
        Assert.False(model.HasBookFailure);
        Assert.Equal("", model.BookFailureText);
    }

    [Theory]
    [InlineData("chapter.mp3")]
    [InlineData("chapter.wav")]
    [InlineData("chapter.m4a")]
    [InlineData("chapter.ogg")]
    [InlineData("chapter.flac")]
    [InlineData("chapter.MP3")]
    public async Task A_single_dropped_audio_file_is_held_by_path(string fileName)
    {
        (MainWindowViewModel model, BookWorkflow workflow) = VoiceSetup("voice-ingress-single");
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-single-source"), fileName);

        await model.DropAsync([path]);

        Assert.Equal(path, model.Voice.VoiceSourcePath);
        Assert.True(model.Voice.HasVoiceSource);
        Assert.Equal(fileName, model.Voice.VoiceSourceName);
        Assert.False(model.Voice.HasVoiceFailure);
        Assert.Equal("", model.Voice.VoiceFailureText);
        Assert.Equal(AppScreen.Voice, model.ActiveScreen);
        Assert.Null(workflow.ReadSnapshot().Import);
    }

    [Fact]
    public async Task An_empty_voice_drop_is_refused_with_the_allow_list()
    {
        (MainWindowViewModel model, BookWorkflow workflow) = VoiceSetup("voice-ingress-empty");

        await model.DropAsync([]);

        AssertVoiceRefusalNamesAllowList(model);
        Assert.False(model.Voice.HasVoiceSource);
        Assert.Null(model.Voice.VoiceSourcePath);
        Assert.Null(workflow.ReadSnapshot().Import);
    }

    [Fact]
    public async Task A_multi_file_voice_drop_merges_in_drop_order()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-ingress-two-merge");
        Directory.CreateDirectory(directory);
        string merged = Path.Combine(directory, "merged.wav");
        File.WriteAllBytes(merged, [0]);
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("voice-ingress-two")));
        var model = TestViewModels.MainWindow(
            workflow,
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
                [new("alpha.", 0.0, 6.0, "S")]),
            merge: (paths, _) => Task.FromResult(new VoiceSourcePool(merged, directory, paths)),
            packing: new VoicePackingSettings(MinClipsPerSpeaker: 1));
        model.ShowVoiceCommand.Execute(null);
        string first = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-two-source"), "a.mp3");
        string second = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-two-source"), "b.wav");

        await model.DropAsync([first, second]);
        await model.VoiceTranscription;

        Assert.False(model.Voice.HasVoiceFailure);
        Assert.Equal(merged, model.Voice.VoiceSourcePath);
        Assert.Equal("a.mp3, b.wav", model.Voice.VoiceSourceName);
        Assert.Null(workflow.ReadSnapshot().Import);
    }

    [Fact]
    public async Task A_second_drop_with_the_same_speaker_labels_replaces_the_rows()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-ingress-redrop-source");
        int calls = 0;
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("voice-ingress-redrop")));
        var model = TestViewModels.MainWindow(
            workflow,
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) =>
            {
                calls++;
                string text = calls == 1 ? "first run here." : "second run here.";
                return Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
                    [new(text, 0.0, 6.0, "S")]);
            },
            packing: new VoicePackingSettings(MinClipsPerSpeaker: 1));
        model.ShowVoiceCommand.Execute(null);

        await model.DropAsync([Path.Combine(directory, "a.mp3")]);
        await model.VoiceTranscription;
        Assert.Contains(model.Voice.ClipRows, row => row.Transcript.Contains("first run here", StringComparison.Ordinal));

        await model.DropAsync([Path.Combine(directory, "b.mp3")]);
        await model.VoiceTranscription;

        Assert.Equal(2, calls);
        Assert.NotEmpty(model.Voice.ClipRows);
        Assert.All(model.Voice.ClipRows, row => Assert.Contains("second run here", row.Transcript, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("clip.mp4")]
    [InlineData("movie.mkv")]
    [InlineData("book.aax")]
    [InlineData("notes.txt")]
    [InlineData("chapter")]
    public async Task A_non_audio_voice_drop_is_refused_with_the_allow_list(string fileName)
    {
        (MainWindowViewModel model, BookWorkflow workflow) = VoiceSetup("voice-ingress-kind");
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-kind-source"), fileName);

        await model.DropAsync([path]);

        AssertVoiceRefusalNamesAllowList(model);
        Assert.False(model.Voice.HasVoiceSource);
        Assert.Null(model.Voice.VoiceSourcePath);
        Assert.Null(workflow.ReadSnapshot().Import);
    }

    [Fact]
    public async Task Voice_ingress_leaves_the_live_book_and_its_lock_untouched()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("voice-ingress-locked"), commits: 1);
        var model = Model(ready.Workflow);
        string? conversionId = ready.Workflow.ReadSnapshot().Import?.ConversionId;
        int chapters = ready.Workflow.ReadSnapshot().Chapters.Count;
        model.ShowVoiceCommand.Execute(null);
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-locked-source"), "chapter.mp3");

        await model.DropAsync([path]);

        Assert.Equal(path, model.Voice.VoiceSourcePath);
        Assert.True(model.HasBookLock);
        Assert.Equal(conversionId, ready.Workflow.ReadSnapshot().Import?.ConversionId);
        Assert.Equal(chapters, ready.Workflow.ReadSnapshot().Chapters.Count);
        Assert.False(model.HasBookFailure);
    }

    [Fact]
    public async Task An_audio_drop_on_the_book_screen_stays_a_book_refusal()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("voice-ingress-routing")));
        var model = Model(workflow);
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-routing-source"), "chapter.mp3");

        await model.DropAsync([path]);

        Assert.Equal("Drop an EPUB file; other files cannot be imported.", model.BookFailureText);
        Assert.False(model.Voice.HasVoiceSource);
        Assert.False(model.Voice.HasVoiceFailure);
        Assert.Equal(AppScreen.Book, model.ActiveScreen);
    }

    [Fact]
    public void The_picked_audio_file_is_held_like_a_drop()
    {
        (MainWindowViewModel model, _) = VoiceSetup("voice-ingress-picker");
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-picker-source"), "chapter.ogg");
        model.PickVoiceAudioPath = () => path;

        Assert.True(model.VoiceAudioCommand.CanExecute(null));
        model.VoiceAudioCommand.Execute(null);

        Assert.Equal(path, model.Voice.VoiceSourcePath);
        Assert.True(model.Voice.HasVoiceSource);
        Assert.False(model.Voice.HasVoiceFailure);
    }

    [Fact]
    public void The_voice_browse_command_is_disabled_before_the_view_injects_its_picker()
    {
        (MainWindowViewModel model, _) = VoiceSetup("voice-ingress-picker-missing");

        Assert.False(model.VoiceAudioCommand.CanExecute(null));
    }

    [Fact]
    public void A_cancelled_voice_pick_is_a_silent_no_op()
    {
        (MainWindowViewModel model, _) = VoiceSetup("voice-ingress-picker-cancel");
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-picker-cancel-source"), "chapter.wav");
        model.PickVoiceAudioPath = () => path;
        model.VoiceAudioCommand.Execute(null);
        model.PickVoiceAudioPath = () => null;

        model.VoiceAudioCommand.Execute(null);

        Assert.Equal(path, model.Voice.VoiceSourcePath);
        Assert.True(model.Voice.HasVoiceSource);
        Assert.False(model.Voice.HasVoiceFailure);
        Assert.Equal("", model.Voice.VoiceFailureText);
    }

    [Fact]
    public void A_refused_voice_pick_keeps_the_held_source()
    {
        (MainWindowViewModel model, _) = VoiceSetup("voice-ingress-picker-refused");
        string held = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-picker-refused-source"), "chapter.mp3");
        model.PickVoiceAudioPath = () => held;
        model.VoiceAudioCommand.Execute(null);
        string drm = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-picker-refused-source"), "book.aax");
        model.PickVoiceAudioPath = () => drm;

        model.VoiceAudioCommand.Execute(null);

        AssertVoiceRefusalNamesAllowList(model);
        Assert.Equal(held, model.Voice.VoiceSourcePath);
    }

    [Fact]
    public void The_voice_picker_filter_names_the_allow_list()
    {
        foreach (string token in AllowList)
            Assert.Contains(token, VoiceViewModel.AudioFileFilter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_voice_refusal_is_one_error_row_beside_the_page_line()
    {
        (MainWindowViewModel model, _) = VoiceSetup("voice-ingress-bottom-line");
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-ingress-bottom-line-source"), "book.aax");

        await model.DropAsync([path]);
        model.ShowBookCommand.Execute(null);

        Assert.True(model.Voice.HasVoiceFailure);
        ActivityLineViewModel row = Assert.Single(model.Activity.Lines, line => line.IsEntry);
        Assert.True(row.IsError);
        Assert.Contains(model.Voice.VoiceFailureText, row.Message, StringComparison.Ordinal);
    }
}
