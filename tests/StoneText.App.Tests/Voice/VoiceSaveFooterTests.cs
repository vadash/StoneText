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
/// The docked save footer at the view-model seam: enablement from kept, golden, and name,
/// live counts after keep toggles, and the save paths through a scripted save delegate.
/// The delegate stands in for the composition root's package writer, so no process spawns.
/// </summary>
public sealed class VoiceSaveFooterTests
{
    private static List<ReferenceClip> Clips(int count) => Enumerable.Range(0, count)
        .Select(i => new ReferenceClip(i, i * 6.0, 6.0, $"clip {i} transcript"))
        .ToList();

    private static VoiceViewModel Model(
        IReadOnlyList<ReferenceClip>? clips = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null) =>
        new VoiceViewModel(
            (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>([]),
            _ => clips ?? Clips(3),
            new ScriptedPreviewPlayer(),
            save);

    private static async Task<VoiceViewModel> ReviewedAsync(
        IReadOnlyList<ReferenceClip>? clips = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        string name = "Test Voice",
        IEnumerable<int>? kept = null)
    {
        VoiceViewModel model = Model(clips, save);
        await model.AcceptForReviewAsync("chapter.mp3");
        foreach (int index in kept ?? [])
            model.ToggleVoiceKeepCommand.Execute(index);
        model.VoiceName = name;
        return model;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Save_needs_two_kept_clips(int clipCount)
    {
        VoiceViewModel model = await ReviewedAsync(Clips(clipCount));

        Assert.False(model.CanSaveVoice);
        Assert.False(model.SaveVoiceCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_name_blocks_save_until_named(string name)
    {
        VoiceViewModel model = await ReviewedAsync(name: name, kept: [0, 1]);

        Assert.False(model.CanSaveVoice);
        Assert.False(model.SaveVoiceCommand.CanExecute(null));

        model.VoiceName = "Ada";

        Assert.True(model.CanSaveVoice);
        Assert.True(model.SaveVoiceCommand.CanExecute(null));
    }

    [Fact]
    public async Task Two_kept_clips_with_a_golden_and_a_name_enable_save()
    {
        VoiceViewModel model = await ReviewedAsync(kept: [0, 1]);

        Assert.Equal(2, model.KeptCount);
        Assert.True(model.HasGolden);
        Assert.Equal(1, model.GoldenCount);
        Assert.True(model.CanSaveVoice);
    }

    [Fact]
    public async Task Keep_toggles_keep_counts_and_save_live()
    {
        VoiceViewModel model = await ReviewedAsync();
        var changed = new List<string>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                changed.Add(e.PropertyName);
        };

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.Equal(1, model.KeptCount);
        Assert.False(model.CanSaveVoice);
        Assert.False(model.SaveVoiceCommand.CanExecute(null));
        Assert.Contains(nameof(VoiceViewModel.CanSaveVoice), changed);

        model.ToggleVoiceKeepCommand.Execute(1);

        Assert.Equal(2, model.KeptCount);
        Assert.True(model.CanSaveVoice);
        Assert.True(model.SaveVoiceCommand.CanExecute(null));

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.Equal(1, model.KeptCount);
        Assert.False(model.CanSaveVoice);
    }

    [Fact]
    public async Task Save_without_any_kept_clip_is_blocked_and_calls_nothing()
    {
        bool called = false;
        Task<VoicePackageSaveResult> Save(VoiceSaveArguments arguments, CancellationToken cancellation)
        {
            called = true;
            return Task.FromResult(new VoicePackageSaveResult("", "", []));
        }
        VoiceViewModel model = await ReviewedAsync(save: Save);

        Assert.Equal(0, model.KeptCount);
        Assert.False(model.HasGolden);
        Assert.False(model.SaveVoiceCommand.CanExecute(null));

        await model.SaveVoiceAsync();

        Assert.False(called);
        Assert.Equal(3, model.ClipRows.Count);
    }

    [Fact]
    public async Task Failed_save_shows_the_writer_line_and_keeps_rows()
    {
        const string line = "The golden clip could not be measured for loudness.";
        VoiceViewModel model = await ReviewedAsync(
            kept: [0, 1, 2],
            save: (_, cancellation) => Task.FromException<VoicePackageSaveResult>(new VoicePackageSaveException(line)));
        await model.SaveVoiceAsync();

        Assert.Equal(line, model.VoiceFailureText);
        Assert.True(model.HasVoiceFailure);
        Assert.Equal("", model.VoiceStageText);
        Assert.False(model.IsSaving);
        Assert.Equal(3, model.ClipRows.Count);
        Assert.Equal(3, model.KeptCount);
    }

    [Fact]
    public async Task Golden_count_reads_one_when_starred_and_zero_without()
    {
        VoiceViewModel model = await ReviewedAsync();

        Assert.Equal(0, model.GoldenCount);
        Assert.False(model.HasGolden);

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.Equal(1, model.GoldenCount);
        Assert.True(model.HasGolden);

        model.ToggleVoiceKeepCommand.Execute(0);

        Assert.Equal(0, model.GoldenCount);
        Assert.False(model.HasGolden);
    }

    [Fact]
    public async Task Unexpected_save_failure_shows_its_line_and_keeps_rows()
    {
        const string line = "The bundled FFmpeg tools are missing: ffmpeg.exe.";
        VoiceViewModel model = await ReviewedAsync(
            kept: [0, 1, 2],
            save: (_, _) => Task.FromException<VoicePackageSaveResult>(new InvalidOperationException(line)));

        await model.SaveVoiceAsync();

        Assert.Equal(line, model.VoiceFailureText);
        Assert.True(model.HasVoiceFailure);
        Assert.Equal(3, model.ClipRows.Count);
        Assert.Equal(3, model.KeptCount);
        Assert.False(model.IsSaving);
    }

    [Fact]
    public async Task Cancelled_save_leaves_rows_and_lines_intact()
    {
        VoiceViewModel model = await ReviewedAsync(
            kept: [0, 1, 2],
            save: (_, cancellation) => Task.FromException<VoicePackageSaveResult>(new OperationCanceledException()));

        await model.SaveVoiceAsync();

        Assert.False(model.HasVoiceFailure);
        Assert.Equal("", model.VoiceStageText);
        Assert.False(model.IsSaving);
        Assert.Equal(3, model.ClipRows.Count);
        Assert.Equal(3, model.KeptCount);
        Assert.True(model.HasGolden);
    }

    [Fact]
    public async Task Successful_save_reports_the_stage_and_keeps_the_review_for_resave()
    {
        VoiceSaveArguments? captured = null;
        Task<VoicePackageSaveResult> Save(VoiceSaveArguments args, CancellationToken _)
        {
            captured = args;
            return Task.FromResult(new VoicePackageSaveResult(
                Path.Combine("area", "test-voice"), Path.Combine("area", "test-voice", "voice.json"), []));
        }
        VoiceViewModel model = await ReviewedAsync(kept: [0, 1, 2], save: Save);
        model.VoiceGender = VoiceGender.Female;
        model.VoiceAccent = VoiceAccent.Uk;
        model.VoiceNote = "A note on the voice.";
        model.SetVoiceGoldenCommand.Execute(2);

        model.SaveVoiceCommand.Execute(null);
        await model.VoiceSave;

        Assert.NotNull(captured);
        Assert.Equal(["clip 0 transcript", "clip 1 transcript", "clip 2 transcript"],
            captured.KeptClips.Select(clip => clip.Transcript));
        Assert.Equal([2], captured.KeptClips.Where(clip => clip.IsGolden).Select(clip => clip.Index));
        Assert.Equal("chapter.mp3", captured.SourcePath);
        Assert.Equal("Test Voice", captured.Name);
        Assert.Equal(VoiceGender.Female, captured.Gender);
        Assert.Equal(VoiceAccent.Uk, captured.Accent);
        Assert.Equal("A note on the voice.", captured.Note);
        Assert.Equal("Saved Test Voice: 3 clips.", model.VoiceStageText);
        Assert.True(model.HasVoiceStage);
        Assert.False(model.HasVoiceFailure);
        Assert.False(model.IsSaving);
        Assert.Equal(3, model.ClipRows.Count);
        Assert.Equal(3, model.KeptCount);
        Assert.Equal("Test Voice", model.VoiceName);
    }

    [Fact]
    public async Task Save_flows_through_the_shell_constructor_like_transcribe_and_slice()
    {
        var words = new List<SttProtocol.SttWord> { new("alpha.", 0.0, 6.0) };
        var workflow = BookWorkflowFixture.Open(
            Path.Combine(WorkPaths.NewCaseDirectory("voice-save-shell"), "data"));
        bool called = false;
        Task<VoicePackageSaveResult> Save(VoiceSaveArguments arguments, CancellationToken cancellation)
        {
            called = true;
            return Task.FromResult(new VoicePackageSaveResult("", "", []));
        }
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words),
            slice: _ => Clips(3),
            save: Save);
        string path = Path.Combine(WorkPaths.NewCaseDirectory("voice-save-shell-source"), "chapter.mp3");
        model.ShowVoiceCommand.Execute(null);

        await model.DropAsync([path]);
        await model.VoiceTranscription;
        model.Voice.ToggleVoiceKeepCommand.Execute(0);
        model.Voice.ToggleVoiceKeepCommand.Execute(1);
        model.Voice.ToggleVoiceKeepCommand.Execute(2);
        model.Voice.VoiceName = "Shell Voice";

        Assert.True(model.Voice.SaveVoiceCommand.CanExecute(null));

        model.Voice.SaveVoiceCommand.Execute(null);
        await model.Voice.VoiceSave;

        Assert.True(called);
        Assert.Equal("Saved Shell Voice: 3 clips.", model.Voice.VoiceStageText);
    }
}
