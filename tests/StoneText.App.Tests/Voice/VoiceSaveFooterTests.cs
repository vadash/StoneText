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
/// The per-speaker save headers at the view-model seam: a group enables Save only with two
/// kept clips, its own golden star, and a name; a save hands only that group's pieces to the
/// save delegate; the review and the source pool survive every save.
/// </summary>
public sealed class VoiceSaveFooterTests
{
    private static List<SttProtocol.SttWord> Words(int clips, string speaker = "S") =>
        Enumerable.Range(0, clips)
            .Select(i => new SttProtocol.SttWord($"clip{i}.", i * 7.0, i * 7.0 + 6.0, speaker))
            .ToList();

    private static VoiceViewModel Model(
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>>? transcribe = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>>? merge = null,
        VoicePackingSettings? packing = null) =>
        new(
            transcribe ?? ((_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(4))),
            new ScriptedPreviewPlayer(),
            save,
            merge,
            packing ?? new VoicePackingSettings(MinClipsPerSpeaker: 1));

    private static async Task<VoiceViewModel> ReviewedAsync(
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>>? transcribe = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        string name = "Test Voice",
        IEnumerable<int>? kept = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>>? merge = null)
    {
        VoiceViewModel model = Model(transcribe, save, merge);
        await model.AcceptForReviewAsync("chapter.mp3");
        foreach (int index in kept ?? [])
            model.ToggleVoiceKeepCommand.Execute(index);
        model.SpeakerGroups[0].Name = name;
        return model;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Save_needs_two_kept_clips_in_the_group(int clipCount)
    {
        VoiceViewModel model = await ReviewedAsync(kept: Enumerable.Range(0, clipCount));

        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];

        Assert.False(group.CanSave);
        Assert.False(group.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_name_blocks_group_save_until_named(string name)
    {
        VoiceViewModel model = await ReviewedAsync(kept: [0, 1], name: name);

        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];

        Assert.True(group.HasGolden);
        Assert.False(group.CanSave);

        group.Name = "Named";

        Assert.True(group.CanSave);
    }

    [Fact]
    public async Task Two_kept_clips_with_a_group_golden_and_a_name_enable_save()
    {
        VoiceViewModel model = await ReviewedAsync(kept: [0, 1]);

        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];

        Assert.Equal(2, group.KeptCount);
        Assert.True(group.HasGolden);
        Assert.True(group.CanSave);
        Assert.True(group.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Keep_toggles_group_counts_and_save_live()
    {
        VoiceViewModel model = await ReviewedAsync();

        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];
        Assert.Equal(0, group.KeptCount);

        model.ToggleVoiceKeepCommand.Execute(0);
        Assert.Equal(1, group.KeptCount);
        Assert.True(group.HasGolden);

        model.ToggleVoiceKeepCommand.Execute(1);
        Assert.Equal(2, group.KeptCount);
        Assert.True(group.CanSave);

        model.ToggleVoiceKeepCommand.Execute(0);
        Assert.False(group.CanSave);
        Assert.True(model.ClipRows[1].IsGolden);
    }

    [Fact]
    public async Task Save_without_any_kept_clip_is_blocked_and_calls_nothing()
    {
        int calls = 0;
        VoiceViewModel model = await ReviewedAsync(
            save: (_, _) => { calls++; return Task.FromResult(Result()); });

        model.SpeakerGroups[0].SaveCommand.Execute(null);
        await model.VoiceSave;

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Failed_save_shows_the_writer_line_and_keeps_rows()
    {
        VoiceViewModel model = await ReviewedAsync(
            save: (_, _) => Task.FromException<VoicePackageSaveResult>(
                new VoicePackageSaveException("The voice could not be saved: disk full.")),
            kept: [0, 1]);

        model.SpeakerGroups[0].SaveCommand.Execute(null);
        await model.VoiceSave;

        Assert.Contains("disk full", model.VoiceFailureText, StringComparison.Ordinal);
        Assert.Equal(4, model.ClipRows.Count);
        Assert.Equal(2, model.SpeakerGroups[0].KeptCount);
    }

    [Fact]
    public async Task Golden_count_reads_one_per_group_when_starred()
    {
        VoiceViewModel model = await ReviewedAsync(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
                [.. Words(2, "A"), .. Words(2, "B")]));

        Assert.Equal(0, model.GoldenCount);
        model.ToggleVoiceKeepCommand.Execute(0);
        Assert.Equal(1, model.GoldenCount);
        model.ToggleVoiceKeepCommand.Execute(2);
        Assert.Equal(2, model.GoldenCount);
    }

    [Fact]
    public async Task Successful_group_save_hands_only_that_groups_kept_pieces()
    {
        VoiceSaveArguments? captured = null;
        VoiceViewModel model = await ReviewedAsync(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
                [.. Words(3, "A"), .. Words(3, "B")]),
            save: (arguments, _) => { captured = arguments; return Task.FromResult(Result()); },
            kept: [0, 1],
            name: "Alpha");
        VoiceSpeakerGroupViewModel second = model.SpeakerGroups[1];
        second.Name = "Bravo";
        model.ToggleVoiceKeepCommand.Execute(3);
        model.ToggleVoiceKeepCommand.Execute(4);

        model.SpeakerGroups[0].SaveCommand.Execute(null);
        await model.VoiceSave;

        Assert.NotNull(captured);
        Assert.Equal("Alpha", captured!.Name);
        Assert.Equal(2, captured.KeptClips.Count);
        Assert.All(captured.KeptClips, clip => Assert.NotNull(clip.Pieces));
        Assert.All(captured.KeptClips, clip => Assert.Equal("A", clip.Pieces![0].Speaker));
        Assert.Equal("Saved Alpha: 2 clips.", model.VoiceStageText);
        Assert.Single(model.SpeakerGroups[0].Rows, row => row.IsGolden);
        Assert.Equal(2, second.KeptCount);
    }

    [Fact]
    public async Task Four_speakers_save_through_four_per_speaker_saves()
    {
        var calls = new List<VoiceSaveArguments>();
        VoiceViewModel model = await ReviewedAsync(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
                [
                    .. Words(2, "A"), .. Words(2, "B"), .. Words(2, "C"), .. Words(2, "D"),
                ]),
            save: (arguments, _) => { calls.Add(arguments); return Task.FromResult(Result()); });

        Assert.Equal(4, model.SpeakerGroups.Count);
        for (int group = 0; group < 4; group++)
        {
            model.SpeakerGroups[group].Name = $"Voice {group}";
            model.ToggleVoiceKeepCommand.Execute(group * 2);
            model.ToggleVoiceKeepCommand.Execute(group * 2 + 1);
            model.SpeakerGroups[group].SaveCommand.Execute(null);
            await model.VoiceSave;
        }

        Assert.Equal(4, calls.Count);
        Assert.Equal(["Voice 0", "Voice 1", "Voice 2", "Voice 3"], calls.Select(call => call.Name));
        Assert.All(calls, call => Assert.Equal(2, call.KeptClips.Count));
    }

    [Fact]
    public async Task The_source_pool_survives_every_save()
    {
        string directory = WorkPaths.NewCaseDirectory("voice-pool-survives-save");
        string merged = Path.Combine(directory, "merged.wav");
        File.WriteAllBytes(merged, [0]);
        VoiceSourcePool pool = new(merged, directory, ["one.mp3", "two.mp3"]);
        VoiceViewModel model = await ReviewedAsync(
            save: (_, _) => Task.FromResult(Result()),
            kept: [0, 1],
            merge: (_, _) => Task.FromResult(pool));

        model.SpeakerGroups[0].SaveCommand.Execute(null);
        await model.VoiceSave;
        model.SpeakerGroups[0].SaveCommand.Execute(null);
        await model.VoiceSave;

        Assert.Equal(merged, model.VoiceSourcePath);
        Assert.True(Directory.Exists(directory));
        Assert.Equal("chapter.mp3", model.VoiceSourceName);
    }

    [Fact]
    public async Task Header_edits_survive_a_keep_toggle()
    {
        VoiceViewModel model = await ReviewedAsync();
        VoiceSpeakerGroupViewModel group = model.SpeakerGroups[0];
        group.Name = "Narrator";
        group.Gender = VoiceGender.Female;
        group.Accent = VoiceAccent.Uk;
        group.Note = "Warm.";

        model.ToggleVoiceKeepCommand.Execute(0);

        VoiceSpeakerGroupViewModel after = model.SpeakerGroups[0];
        Assert.Same(group, after);
        Assert.Equal("Narrator", after.Name);
        Assert.Equal(VoiceGender.Female, after.Gender);
        Assert.Equal(VoiceAccent.Uk, after.Accent);
        Assert.Equal("Warm.", after.Note);
    }

    [Fact]
    public async Task Header_name_defaults_to_the_rank_number()
    {
        VoiceViewModel model = Model(
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(
                [.. Words(2, "A"), .. Words(2, "B")]));
        await model.AcceptForReviewAsync("chapter.mp3");

        Assert.Equal("001", model.SpeakerGroups[0].Name);
        Assert.Equal("001", model.SpeakerGroups[0].NumberLabel);
        Assert.Equal("002", model.SpeakerGroups[1].Name);
    }

    [Fact]
    public async Task Save_flows_through_the_shell_constructor_like_transcription()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-save-shell");
        var workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        VoiceSaveArguments? captured = null;
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(Words(3)),
            save: (arguments, _) => { captured = arguments; return Task.FromResult(Result()); },
            packing: new VoicePackingSettings(MinClipsPerSpeaker: 1));
        model.ShowVoiceCommand.Execute(null);
        await model.DropAsync([Path.Combine(caseDirectory, "chapter.mp3")]);
        await model.VoiceTranscription;
        model.Voice.SpeakerGroups[0].Name = "Shell Voice";
        model.Voice.ToggleVoiceKeepCommand.Execute(0);
        model.Voice.ToggleVoiceKeepCommand.Execute(1);

        model.Voice.SpeakerGroups[0].SaveCommand.Execute(null);
        await model.Voice.VoiceSave;

        Assert.Equal("Shell Voice", captured?.Name);
        Assert.Equal(2, captured?.KeptClips.Count);
    }

    private static VoicePackageSaveResult Result() =>
        new(Path.Combine(Path.GetTempPath(), "voice-package"), "", []);
}
