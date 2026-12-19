using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>Voice shell guards: entry refresh, dirty leave guard, playback stop.</summary>
public sealed class VoiceNavigationTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    private static string NewDataRoot()
    {
        string dir = Path.Combine(WorkPaths.NewCaseDirectory("voice-navigation"), "data");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static MainWindowViewModel Model(
        StoneText.App.Workflow.BookWorkflow workflow,
        ScriptedPreviewPlayer? player = null,
        Func<string, bool>? openFolder = null,
        Action<string>? copyPath = null)
    {
        player ??= new ScriptedPreviewPlayer();
        return TestViewModels.MainWindow(
            workflow,
            StoneText.App.Speech.TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            player,
            TestSettings.Document(workflow.DataRoot),
            voiceOpenFolder: openFolder,
            voiceCopyPath: copyPath);
    }

    private static void WriteNarrator(MainWindowViewModel model)
    {
        string area = model.VoiceLibrary.AreaRoot;
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {"schema_version": 2, "provider": "omnivoice", "name": "Narrator"}
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000001.txt"), "Hello.");
    }

    [Fact]
    public async Task Entering_voice_refreshes_the_saved_list()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot());
        var model = Model(workflow);
        WriteNarrator(model);

        model.ShowVoiceCommand.Execute(null);
        await model.VoiceLibrary.ActiveWork;

        Assert.True(model.IsVoiceActive);
        Assert.NotEmpty(model.VoiceLibrary.Voices);
    }

    [Fact]
    public async Task Leaving_voice_with_dirty_edits_is_guarded_then_runs_after_discard()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot());
        var player = new ScriptedPreviewPlayer();
        var model = Model(workflow, player);
        WriteNarrator(model);
        model.ShowVoiceCommand.Execute(null);
        await model.VoiceLibrary.ActiveWork;
        await model.VoiceLibrary.SelectVoiceAsync("narrator");
        Assert.NotNull(model.VoiceLibrary.SelectedVoice);
        model.VoiceLibrary.SelectedVoice!.Name = "Dirty";

        model.ShowBookCommand.Execute(null);

        Assert.True(model.IsVoiceActive);
        Assert.True(model.VoiceLibrary.IsUnsavedPromptVisible);

        model.VoiceLibrary.UnsavedDiscardCommand.Execute(null);
        await model.VoiceLibrary.ActiveWork;

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
    }

    [Fact]
    public async Task Leaving_voice_stops_both_previews()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot());
        var player = new ScriptedPreviewPlayer();
        var model = Model(workflow, player);
        WriteNarrator(model);
        model.ShowVoiceCommand.Execute(null);
        await model.VoiceLibrary.ActiveWork;
        await model.VoiceLibrary.SelectVoiceAsync("narrator");
        model.VoiceLibrary.PlaySavedClipCommand.Execute("clip-000001");
        Assert.Single(player.OpenedPaths);
        int closesBeforeLeave = player.CloseCount;

        model.ShowBookCommand.Execute(null);

        Assert.True(player.CloseCount >= closesBeforeLeave + 2);
        Assert.All(model.VoiceLibrary.SelectedVoice?.Clips ?? [], clip => Assert.False(clip.IsPlaying));
    }

    [Fact]
    public async Task Creation_and_editor_saves_refresh_the_saved_list()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot());
        var model = Model(workflow);
        WriteNarrator(model);
        model.ShowVoiceCommand.Execute(null);
        await model.VoiceLibrary.ActiveWork;
        int before = model.VoiceLibrary.Voices.Count;

        string other = Path.Combine(model.VoiceLibrary.AreaRoot, "fresh");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "voice.json"), """
            {"schema_version": 2, "provider": "omnivoice", "name": "Fresh"}
            """);
        File.WriteAllBytes(Path.Combine(other, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(other, "clip-000001.txt"), "Hi.");

        model.VoiceLibrary.RefreshCommand.Execute(null);
        await model.VoiceLibrary.ActiveWork;

        Assert.Equal(before + 1, model.VoiceLibrary.Voices.Count);
    }

    [Fact]
    public async Task Entering_voice_lists_both_provider_areas()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot());
        var model = Model(workflow);
        WriteNarrator(model);
        string phonon = Path.Combine(model.VoiceLibrary.PhononAreaRoot, "cherie");
        Directory.CreateDirectory(phonon);
        File.WriteAllBytes(Path.Combine(phonon, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"), [1, 2, 3]);
        File.WriteAllText(
            Path.Combine(phonon, "voice.json"),
            "{\"schema_version\": 2, \"provider\": \"phonon\", \"name\": \"Cherie\", \"accent\": \"FR\"}");

        model.ShowVoiceCommand.Execute(null);
        await model.VoiceLibrary.ActiveWork;

        Assert.Equal(2, model.VoiceLibrary.Voices.Count);
        Assert.Equal(
            ["narrator", "cherie"],
            model.VoiceLibrary.Voices.Select(row => row.VoiceId).ToArray());
    }
}
