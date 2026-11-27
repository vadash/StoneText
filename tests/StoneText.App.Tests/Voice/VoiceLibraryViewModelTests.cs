using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>Saved-voice list/detail over real folders at the library seam.</summary>
public sealed class VoiceLibraryViewModelTests
{
    private static string NewDataRoot()
    {
        string dir = WorkPaths.NewCaseDirectory("voice-library");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteWorkedNarrator(string area)
    {
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 1,
              "id": "narrator-v2",
              "provider": "omnivoice",
              "name": "Narrator",
              "gender": "female",
              "accent": "us",
              "note": "A warm voice.",
              "clips": [{"file": "clip-000000.wav", "transcript": "ignored"}]
            }
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000002.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Hello.");
        File.WriteAllBytes(Path.Combine(folder, "clip-000007.wav"), Pcm16Wav.Encode(new short[9600]));
    }

    private static (VoiceLifecycle Lifecycle, VoiceLibraryViewModel Library, ScriptedPreviewPlayer Player, List<string> Refreshed)
        CreateLibrary(string dataRoot, Func<string, bool>? openFolder = null, Action<string>? copyPath = null)
    {
        var lifecycle = new VoiceLifecycle(dataRoot, TestSettings.Document(dataRoot), _ => { });
        var player = new ScriptedPreviewPlayer();
        var refreshed = new List<string>();
        var library = new VoiceLibraryViewModel(
            lifecycle,
            player,
            refreshCatalogAsync: () => { refreshed.Add("refresh"); return Task.CompletedTask; },
            openFolder: openFolder,
            copyPath: copyPath);
        return (lifecycle, library, player, refreshed);
    }

    private static SavedVoiceViewModel Selected(VoiceLibraryViewModel library)
    {
        Assert.NotNull(library.SelectedVoice);
        return library.SelectedVoice!;
    }

    [Fact]
    public void Worked_example_lists_identifies_rows_and_saves_end_to_end()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, refreshed) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        string folder = Path.Combine(lifecycle.AreaRoot, "narrator");
        byte[] wavBefore = File.ReadAllBytes(Path.Combine(folder, "clip-000002.wav"));

        library.RefreshList();

        var listed = Assert.Single(library.Voices);
        Assert.Equal("narrator", listed.VoiceId);
        Assert.Equal("Narrator", listed.DisplayName);
        Assert.Equal(2, listed.TotalClips);

        library.SelectVoice("narrator");
        SavedVoiceViewModel detail = Selected(library);
        Assert.Equal("narrator", detail.VoiceId);
        Assert.Equal(["clip-000002", "clip-000007"], detail.Clips.Select(clip => clip.Stem));
        Assert.Equal([0.2, 0.4], detail.Clips.Select(clip => clip.DurationSeconds));
        Assert.Equal("Hello.", detail.Clips[0].Transcript);
        Assert.NotNull(detail.Clips[1].ProblemReason);

        detail.Clips[0].Transcript = "Hello there.";
        detail.Clips[1].RemoveCommand.Execute(null);

        library.SaveCommand.Execute(null);

        using var saved = System.Text.Json.JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(folder, "voice.json")));
        Assert.Equal(
            ["accent", "gender", "name", "note", "provider", "schema_version"],
            saved.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name));
        Assert.Equal(2, saved.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal("Hello there.", File.ReadAllText(Path.Combine(folder, "clip-000002.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "clip-000007.wav")));
        Assert.False(File.Exists(Path.Combine(folder, "clip-000007.txt")));
        Assert.Equal(wavBefore, File.ReadAllBytes(Path.Combine(folder, "clip-000002.wav")));
        Assert.Single(refreshed);

        CustomVoiceAreaResult catalog = CustomVoiceCatalog.Read(lifecycle.AreaRoot, "omnivoice");
        VoiceCatalogRecord record = Assert.Single(
            catalog.Records, voice => voice.Reference.VoiceId == "narrator");
        Assert.True(record.Available);
    }

    [Fact]
    public void SelectVoiceCommand_opens_detail_for_listed_voice()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        library.RefreshList();

        Assert.True(library.SelectVoiceCommand.CanExecute("narrator"));
        library.SelectVoiceCommand.Execute("narrator");

        SavedVoiceViewModel detail = Selected(library);
        Assert.Equal("narrator", detail.VoiceId);
        Assert.True(library.IsDetailVisible);
        Assert.False(library.IsListVisible);
    }

    [Fact]
    public void Metadata_edits_are_staged_with_dirty_and_save()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        library.RefreshList();
        library.SelectVoice("narrator");
        SavedVoiceViewModel detail = Selected(library);

        Assert.False(detail.IsDirty);
        detail.Name = "Renamed";
        detail.Gender = VoiceGender.Male;
        detail.Accent = VoiceAccent.Uk;
        detail.Note = "New note.";
        Assert.True(detail.IsDirty);
        Assert.False(library.IsUnsavedPromptVisible);
        detail.Clips[1].Transcript = "Repaired.";

        library.SaveCommand.Execute(null);

        Assert.False(detail.IsDirty);
        Assert.Equal("Renamed", lifecycle.SavedVoiceEditor.Load("narrator").Name);
    }

    [Fact]
    public void Transcript_remove_undo_and_last_usable_block()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        library.RefreshList();
        library.SelectVoice("narrator");
        SavedVoiceViewModel detail = Selected(library);

        detail.Clips[1].RemoveCommand.Execute(null);
        Assert.True(detail.Clips[1].IsRemoved);
        Assert.True(detail.IsDirty);
        detail.Clips[1].RemoveCommand.Execute(null);
        Assert.False(detail.Clips[1].IsRemoved);

        detail.Clips[1].Transcript = "Repaired.";
        detail.Clips[0].RemoveCommand.Execute(null);
        Assert.True(detail.Clips[0].IsRemoved);
        detail.Clips[1].RemoveCommand.Execute(null);
        Assert.False(detail.Clips[1].IsRemoved);
        Assert.False(detail.Clips[1].RemoveCommand.CanExecute(null));
    }

    [Fact]
    public void Damaged_folders_stay_visible_with_reasons()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _) = CreateLibrary(dataRoot);
        string folder = Path.Combine(lifecycle.AreaRoot, "broken");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), "{oops");
        File.WriteAllBytes(Path.Combine(folder, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000001.txt"), "Hi.");
        library.RefreshList();

        var row = Assert.Single(library.Voices);
        Assert.Equal("broken", row.VoiceId);
        Assert.NotNull(row.ProblemReason);
    }

    [Fact]
    public void Conflict_shows_reload_overwrite_bar()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        library.RefreshList();
        library.SelectVoice("narrator");
        SavedVoiceViewModel detail = Selected(library);
        detail.Clips[0].Transcript = "Hello there.";
        detail.Clips[1].RemoveCommand.Execute(null);
        File.WriteAllText(Path.Combine(lifecycle.AreaRoot, "narrator", "clip-000002.txt"), "Outside.");

        library.SaveCommand.Execute(null);

        Assert.True(library.IsConflictVisible);
        Assert.False(string.IsNullOrWhiteSpace(library.ConflictText));

        library.ConflictReloadCommand.Execute(null);
        Assert.False(library.IsConflictVisible);
        detail = Selected(library);
        Assert.False(detail.IsDirty);

        detail.Clips[0].Transcript = "Hello there.";
        detail.Clips[1].RemoveCommand.Execute(null);
        File.WriteAllText(Path.Combine(lifecycle.AreaRoot, "narrator", "clip-000007.txt"), "Outside again.");
        library.SaveCommand.Execute(null);
        Assert.True(library.IsConflictVisible);
        library.ConflictOverwriteCommand.Execute(null);
        Assert.False(library.IsConflictVisible);
        Assert.Equal("Hello there.",
            File.ReadAllText(Path.Combine(lifecycle.AreaRoot, "narrator", "clip-000002.txt")));
    }

    [Fact]
    public void Unsaved_selection_refresh_back_create_and_leave_run_after_save_or_discard()
    {
        string dataRoot = NewDataRoot();
        var (_, library, _, _) = CreateLibrary(dataRoot);
        WriteNarratorAndOther(library);
        library.RefreshList();
        library.SelectVoice("narrator");
        SavedVoiceViewModel detail = Selected(library);
        detail.Name = "Dirty";

        library.SelectVoice("other");
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.Equal("narrator", Selected(library).VoiceId);

        library.UnsavedDiscardCommand.Execute(null);
        Assert.False(library.IsUnsavedPromptVisible);
        Assert.Equal("other", Selected(library).VoiceId);

        Selected(library).Name = "Dirty again";
        library.RefreshCommand.Execute(null);
        Assert.True(library.IsUnsavedPromptVisible);
        library.UnsavedCancelCommand.Execute(null);
        Assert.False(library.IsUnsavedPromptVisible);
        Assert.Equal("other", Selected(library).VoiceId);

        Selected(library).Name = "Dirty for save";
        library.SelectVoice("narrator");
        Assert.True(library.IsUnsavedPromptVisible);
        library.UnsavedSaveCommand.Execute(null);
        Assert.False(library.IsUnsavedPromptVisible);
        Assert.Equal("narrator", Selected(library).VoiceId);

        Selected(library).Name = "Dirty back";
        library.BackCommand.Execute(null);
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.NotNull(library.SelectedVoice);
        library.UnsavedDiscardCommand.Execute(null);
        Assert.Null(library.SelectedVoice);

        library.SelectVoice("narrator");
        Selected(library).Name = "Dirty create";
        library.CreateCommand.Execute(null);
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.False(library.IsCreationMode);
        library.UnsavedDiscardCommand.Execute(null);
        Assert.True(library.IsCreationMode);
        Assert.Null(library.SelectedVoice);
        library.BackCommand.Execute(null);
        Assert.False(library.IsCreationMode);
        library.StopPlayback();
    }

    [Fact]
    public void Leave_with_dirty_shows_prompt_and_runs_after_discard()
    {
        string dataRoot = NewDataRoot();
        var (_, library, _, _) = CreateLibrary(dataRoot);
        WriteNarratorAndOther(library);
        library.RefreshList();
        library.SelectVoice("narrator");
        Selected(library).Name = "Dirty";

        bool left = false;
        Assert.False(library.TryRequestLeave(() => left = true));
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.False(left);

        library.UnsavedDiscardCommand.Execute(null);
        Assert.True(left);
        Assert.False(library.IsUnsavedPromptVisible);
    }

    [Fact]
    public void Folder_delegates_open_and_copy_with_in_window_failure()
    {
        string dataRoot = NewDataRoot();
        var opened = new List<string>();
        var copied = new List<string>();
        var (_, library, _, _) = CreateLibrary(
            dataRoot,
            openFolder: path => { opened.Add(path); return true; },
            copyPath: path => copied.Add(path));
        WriteNarratorAndOther(library);
        library.RefreshList();

        library.OpenVoicesFolderCommand.Execute(null);
        Assert.Single(opened);

        library.SelectVoice("narrator");
        library.OpenVoiceFolderCommand.Execute(null);
        Assert.Equal(2, opened.Count);
        library.CopyVoicePathCommand.Execute(null);
        Assert.Single(copied);

        var (_, failing, _, _) = CreateLibrary(
            NewDataRoot(),
            openFolder: _ => false,
            copyPath: _ => throw new IOException("clipboard busy"));
        WriteNarratorAndOther(failing);
        failing.RefreshList();
        failing.OpenVoicesFolderCommand.Execute(null);
        Assert.True(failing.HasFailure);
        failing.SelectVoice("narrator");
        failing.CopyVoicePathCommand.Execute(null);
        Assert.True(failing.HasFailure);
    }

    [Fact]
    public void Only_one_preview_plays_and_loading_never_autoplays()
    {
        string dataRoot = NewDataRoot();
        var (_, library, player, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(GetArea(library));
        library.RefreshList();
        Assert.Empty(player.OpenedPaths);

        library.SelectVoice("narrator");
        Assert.Empty(player.OpenedPaths);

        bool creationStopped = false;
        library.StopCreationPreview = () => creationStopped = true;
        library.PlaySavedClipCommand.Execute("clip-000002");
        Assert.True(creationStopped);
        Assert.Single(player.OpenedPaths);
        SavedVoiceViewModel selected = Selected(library);
        Assert.True(selected.Clips[0].IsPlaying);

        library.PlaySavedClipCommand.Execute("clip-000007");
        Assert.Equal(2, player.OpenedPaths.Count);
        Assert.False(selected.Clips[0].IsPlaying);

        library.StopPlayback();
        Assert.All(selected.Clips, clip => Assert.False(clip.IsPlaying));
    }

    [Fact]
    public void Back_from_creation_stops_creation_playback_and_clears_its_highlight()
    {
        string dataRoot = NewDataRoot();
        var (_, library, player, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(GetArea(library));
        library.RefreshList();
        library.RequestCreate();
        Assert.True(library.IsCreationMode);

        bool creationCleared = false;
        library.StopCreationPreview = () => creationCleared = true;
        int closes = player.CloseCount;

        library.BackCommand.Execute(null);

        Assert.False(library.IsCreationMode);
        Assert.True(creationCleared);
        Assert.True(player.CloseCount > closes);
    }

    [Fact]
    public void Detail_title_binds_to_the_saved_voice_name()
    {
        string xaml = File.ReadAllText(Path.Combine(WorkPaths.RepoRoot, "src", "StoneText.App", "MainWindow.xaml"));

        Assert.Contains("{Binding VoiceLibrary.SelectedVoice.Name}", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("VoiceLibrary.SelectedVoice.DisplayName", xaml, StringComparison.Ordinal);
        Assert.NotNull(typeof(SavedVoiceViewModel).GetProperty("Name"));
        Assert.Null(typeof(SavedVoiceViewModel).GetProperty("DisplayName"));
    }

    [Fact]
    public void Save_reloads_the_detail_removed_clips_stay_gone_and_pending_still_runs()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _) = CreateLibrary(dataRoot);
        WriteNarratorAndOther(library);
        library.RefreshList();
        library.SelectVoice("narrator");
        SavedVoiceViewModel detail = Selected(library);

        detail.Clips[1].RemoveCommand.Execute(null);
        Assert.True(detail.Clips[1].IsRemoved);

        library.SaveCommand.Execute(null);

        SavedVoiceViewModel afterSave = Selected(library);
        Assert.Same(detail, afterSave);
        Assert.Equal(["clip-000002"], afterSave.Clips.Select(clip => clip.Stem));
        Assert.False(afterSave.IsDirty);
        Assert.False(File.Exists(Path.Combine(lifecycle.AreaRoot, "narrator", "clip-000007.wav")));
        Assert.False(library.RemoveSavedClipCommand.CanExecute("clip-000007"));

        var listed = Assert.Single(library.Voices, voice => voice.VoiceId == "narrator");
        Assert.Equal(afterSave.TotalClips, listed.TotalClips);
        Assert.Equal(afterSave.UsableClips, listed.UsableClips);
        Assert.Contains(
            $"Saved narrator: {afterSave.UsableClips} of {afterSave.TotalClips} clips usable.",
            library.StatusText,
            StringComparison.Ordinal);

        afterSave.Name = "Renamed";
        library.SelectVoice("other");
        Assert.True(library.IsUnsavedPromptVisible);
        library.UnsavedSaveCommand.Execute(null);
        Assert.False(library.IsUnsavedPromptVisible);
        Assert.Equal("other", Selected(library).VoiceId);
        Assert.False(Selected(library).IsDirty);
    }

    private static void WriteNarratorAndOther(VoiceLibraryViewModel library)
    {
        WriteWorkedNarrator(library.AreaRoot);
        string other = Path.Combine(library.AreaRoot, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "voice.json"), """
            {"schema_version": 2, "provider": "omnivoice", "name": "Other"}
            """);
        File.WriteAllBytes(Path.Combine(other, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(other, "clip-000001.txt"), "Hi.");
    }

    private static string GetArea(VoiceLibraryViewModel library) => library.AreaRoot;
}
