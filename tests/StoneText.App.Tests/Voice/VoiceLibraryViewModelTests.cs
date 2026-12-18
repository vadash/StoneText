using StoneText.App.Conversion;
using StoneText.App.Previews;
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

    private static (VoiceLifecycle Lifecycle, VoiceLibraryViewModel Library, ScriptedPreviewPlayer Player, List<string> Refreshed, StoneText.App.Persistence.ConfigDocument Document)
        CreateLibrary(
            string dataRoot,
            Func<string, bool>? openFolder = null,
            Action<string>? copyPath = null,
            PreviewAudition? audition = null)
    {
        var document = TestSettings.Document(dataRoot);
        var lifecycle = new VoiceLifecycle(dataRoot, document, _ => { });
        var player = new ScriptedPreviewPlayer();
        var refreshed = new List<string>();
        var library = new VoiceLibraryViewModel(
            lifecycle,
            player,
            audition: audition,
            refreshCatalogAsync: () => { refreshed.Add("refresh"); return Task.CompletedTask; },
            openFolder: openFolder,
            copyPath: copyPath);
        return (lifecycle, library, player, refreshed, document);
    }

    private static SavedVoiceViewModel Selected(VoiceLibraryViewModel library)
    {
        Assert.NotNull(library.SelectedVoice);
        return library.SelectedVoice!;
    }

    [Fact]
    public async Task Worked_example_lists_identifies_rows_and_saves_end_to_end()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, refreshed, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        string folder = Path.Combine(lifecycle.AreaRoot, "narrator");
        byte[] wavBefore = File.ReadAllBytes(Path.Combine(folder, "clip-000002.wav"));

        await library.RefreshListAsync();

        var listed = Assert.Single(library.Voices);
        Assert.Equal("narrator", listed.VoiceId);
        Assert.Equal("Narrator", listed.DisplayName);
        Assert.Equal(2, listed.TotalClips);

        await library.SelectVoiceAsync("narrator");
        SavedVoiceViewModel detail = Selected(library);
        Assert.Equal("narrator", detail.VoiceId);
        Assert.Equal(["clip-000002", "clip-000007"], detail.Clips.Select(clip => clip.Stem));
        Assert.Equal([0.2, 0.4], detail.Clips.Select(clip => clip.DurationSeconds));
        Assert.Equal("Hello.", detail.Clips[0].Transcript);
        Assert.NotNull(detail.Clips[1].ProblemReason);

        detail.Clips[0].Transcript = "Hello there.";
        detail.Clips[1].RemoveCommand.Execute(null);

        await library.SaveAsync();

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
    public async Task SelectVoiceCommand_opens_detail_for_listed_voice()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        await library.RefreshListAsync();
        SavedVoiceSummaryViewModel row = library.Voices.Single(voice => voice.VoiceId == "narrator");

        Assert.True(library.SelectVoiceCommand.CanExecute(row));
        library.SelectVoiceCommand.Execute(row);
        await library.ActiveWork;

        SavedVoiceViewModel detail = Selected(library);
        Assert.Equal("narrator", detail.VoiceId);
        Assert.True(library.IsDetailVisible);
        Assert.False(library.IsListVisible);
    }

    [Fact]
    public async Task Metadata_edits_are_staged_with_dirty_and_save()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        await library.RefreshListAsync();
        await library.SelectVoiceAsync("narrator");
        SavedVoiceViewModel detail = Selected(library);

        Assert.False(detail.IsDirty);
        detail.Name = "Renamed";
        detail.Gender = VoiceGender.Male;
        detail.Accent = VoiceAccent.Uk;
        detail.Note = "New note.";
        Assert.True(detail.IsDirty);
        Assert.False(library.IsUnsavedPromptVisible);
        detail.Clips[1].Transcript = "Repaired.";

        await library.SaveAsync();

        Assert.False(detail.IsDirty);
        Assert.Equal("Renamed", lifecycle.SavedVoiceEditor.Load("narrator").Name);
    }

    [Fact]
    public async Task Transcript_remove_undo_and_last_usable_block()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        await library.RefreshListAsync();
        await library.SelectVoiceAsync("narrator");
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
    public async Task Damaged_folders_stay_visible_with_reasons()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        string folder = Path.Combine(lifecycle.AreaRoot, "broken");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), "{oops");
        File.WriteAllBytes(Path.Combine(folder, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000001.txt"), "Hi.");
        await library.RefreshListAsync();

        var row = Assert.Single(library.Voices);
        Assert.Equal("broken", row.VoiceId);
        Assert.NotNull(row.ProblemReason);
    }

    [Fact]
    public async Task Conflict_shows_reload_overwrite_bar()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        await library.RefreshListAsync();
        await library.SelectVoiceAsync("narrator");
        SavedVoiceViewModel detail = Selected(library);
        detail.Clips[0].Transcript = "Hello there.";
        detail.Clips[1].RemoveCommand.Execute(null);
        File.WriteAllText(Path.Combine(lifecycle.AreaRoot, "narrator", "clip-000002.txt"), "Outside.");

        await library.SaveAsync();

        Assert.True(library.IsConflictVisible);
        Assert.False(string.IsNullOrWhiteSpace(library.ConflictText));

        library.ConflictReloadCommand.Execute(null);
        await library.ActiveWork;
        Assert.False(library.IsConflictVisible);
        detail = Selected(library);
        Assert.False(detail.IsDirty);

        detail.Clips[0].Transcript = "Hello there.";
        detail.Clips[1].RemoveCommand.Execute(null);
        File.WriteAllText(Path.Combine(lifecycle.AreaRoot, "narrator", "clip-000007.txt"), "Outside again.");
        await library.SaveAsync();
        Assert.True(library.IsConflictVisible);
        library.ConflictOverwriteCommand.Execute(null);
        await library.ActiveWork;
        Assert.False(library.IsConflictVisible);
        Assert.Equal("Hello there.",
            File.ReadAllText(Path.Combine(lifecycle.AreaRoot, "narrator", "clip-000002.txt")));
    }

    [Fact]
    public async Task Unsaved_selection_refresh_back_create_and_leave_run_after_save_or_discard()
    {
        string dataRoot = NewDataRoot();
        var (_, library, _, _, _) = CreateLibrary(dataRoot);
        WriteNarratorAndOther(library);
        await library.RefreshListAsync();
        await library.SelectVoiceAsync("narrator");
        SavedVoiceViewModel detail = Selected(library);
        detail.Name = "Dirty";

        await library.SelectVoiceAsync("other");
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.Equal("narrator", Selected(library).VoiceId);

        library.UnsavedDiscardCommand.Execute(null);
        await library.ActiveWork;
        Assert.False(library.IsUnsavedPromptVisible);
        Assert.Equal("other", Selected(library).VoiceId);

        Selected(library).Name = "Dirty again";
        library.RefreshCommand.Execute(null);
        await library.ActiveWork;
        Assert.True(library.IsUnsavedPromptVisible);
        library.UnsavedCancelCommand.Execute(null);
        Assert.False(library.IsUnsavedPromptVisible);
        Assert.Equal("other", Selected(library).VoiceId);

        Selected(library).Name = "Dirty for save";
        await library.SelectVoiceAsync("narrator");
        Assert.True(library.IsUnsavedPromptVisible);
        library.UnsavedSaveCommand.Execute(null);
        await library.ActiveWork;
        Assert.False(library.IsUnsavedPromptVisible);
        Assert.Equal("narrator", Selected(library).VoiceId);

        Selected(library).Name = "Dirty back";
        library.BackCommand.Execute(null);
        await library.ActiveWork;
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.NotNull(library.SelectedVoice);
        library.UnsavedDiscardCommand.Execute(null);
        await library.ActiveWork;
        Assert.Null(library.SelectedVoice);

        await library.SelectVoiceAsync("narrator");
        Selected(library).Name = "Dirty create";
        library.CreateCommand.Execute(null);
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.False(library.IsCreationMode);
        library.UnsavedDiscardCommand.Execute(null);
        await library.ActiveWork;
        Assert.True(library.IsCreationMode);
        Assert.Null(library.SelectedVoice);
        library.BackCommand.Execute(null);
        await library.ActiveWork;
        Assert.False(library.IsCreationMode);
        library.StopPlayback();
    }

    [Fact]
    public async Task Leave_with_dirty_shows_prompt_and_runs_after_discard()
    {
        string dataRoot = NewDataRoot();
        var (_, library, _, _, _) = CreateLibrary(dataRoot);
        WriteNarratorAndOther(library);
        await library.RefreshListAsync();
        await library.SelectVoiceAsync("narrator");
        Selected(library).Name = "Dirty";

        bool left = false;
        Assert.False(library.TryRequestLeave(() => left = true));
        Assert.True(library.IsUnsavedPromptVisible);
        Assert.False(left);

        library.UnsavedDiscardCommand.Execute(null);
        await library.ActiveWork;
        Assert.True(left);
        Assert.False(library.IsUnsavedPromptVisible);
    }

    [Fact]
    public async Task Folder_delegates_open_and_copy_with_in_window_failure()
    {
        string dataRoot = NewDataRoot();
        var opened = new List<string>();
        var copied = new List<string>();
        var (_, library, _, _, _) = CreateLibrary(
            dataRoot,
            openFolder: path => { opened.Add(path); return true; },
            copyPath: path => copied.Add(path));
        WriteNarratorAndOther(library);
        await library.RefreshListAsync();

        library.OpenVoicesFolderCommand.Execute(null);
        Assert.Single(opened);

        await library.SelectVoiceAsync("narrator");
        library.OpenVoiceFolderCommand.Execute(null);
        Assert.Equal(2, opened.Count);
        library.CopyVoicePathCommand.Execute(null);
        Assert.Single(copied);

        var (_, failing, _, _, _) = CreateLibrary(
            NewDataRoot(),
            openFolder: _ => false,
            copyPath: _ => throw new IOException("clipboard busy"));
        WriteNarratorAndOther(failing);
        await failing.RefreshListAsync();
        failing.OpenVoicesFolderCommand.Execute(null);
        Assert.True(failing.HasFailure);
        await failing.SelectVoiceAsync("narrator");
        failing.CopyVoicePathCommand.Execute(null);
        Assert.True(failing.HasFailure);
    }

    [Fact]
    public async Task Only_one_preview_plays_and_loading_never_autoplays()
    {
        string dataRoot = NewDataRoot();
        var (_, library, player, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(GetArea(library));
        await library.RefreshListAsync();
        Assert.Empty(player.OpenedPaths);

        await library.SelectVoiceAsync("narrator");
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
    public async Task Back_from_creation_stops_creation_playback_and_clears_its_highlight()
    {
        string dataRoot = NewDataRoot();
        var (_, library, player, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(GetArea(library));
        await library.RefreshListAsync();
        library.RequestCreate();
        Assert.True(library.IsCreationMode);

        bool creationCleared = false;
        library.StopCreationPreview = () => creationCleared = true;
        int closes = player.CloseCount;

        library.BackCommand.Execute(null);
        await library.ActiveWork;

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
    public async Task Save_reloads_the_detail_removed_clips_stay_gone_and_pending_still_runs()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        WriteNarratorAndOther(library);
        await library.RefreshListAsync();
        await library.SelectVoiceAsync("narrator");
        SavedVoiceViewModel detail = Selected(library);

        detail.Clips[1].RemoveCommand.Execute(null);
        Assert.True(detail.Clips[1].IsRemoved);

        await library.SaveAsync();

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
        await library.SelectVoiceAsync("other");
        Assert.True(library.IsUnsavedPromptVisible);
        library.UnsavedSaveCommand.Execute(null);
        await library.ActiveWork;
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

    private static string WritePhononVoice(string area) => WritePhononVoice(area, "cherie");

    private static string WritePhononVoice(string area, string folderName)
    {
        string folder = Path.Combine(area, folderName);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"), [1, 2, 3]);
        File.WriteAllText(
            Path.Combine(folder, "voice.json"),
            "{\"schema_version\": 2, \"provider\": \"phonon\", \"name\": \"Cherie (French seductress)\","
            + " \"gender\": \"female\", \"accent\": \"FR\", \"note\": \"A low, breathy voice.\"}");
        return folder;
    }

    private static PreviewAudition PhononAudition(string dataRoot, ScriptedPreviewPlayer player)
    {
        var providers = new TtsProviderRegistry(new ScriptedProvider(
            new TtsCatalogResult([], "fixture-catalog-1", DateTimeOffset.UnixEpoch),
            ScriptedProvider.WavWriting(Pcm16Wav.Encode(new short[4800]), 4800),
            ScriptedProviderDescriptions.Local("phonon")));
        return new PreviewAudition(
            new PreviewStore(
                new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence),
            providers,
            () => null,
            _ => SynthesisIdentity.UnpublishedRevision,
            new PreviewWorkPriority(),
            player,
            action => action());
    }

    [Fact]
    public async Task List_combines_both_providers_with_the_phonon_title_and_accent_line()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        WriteWorkedNarrator(lifecycle.AreaRoot);
        WritePhononVoice(lifecycle.PhononAreaRoot);

        await library.RefreshListAsync();

        Assert.Equal(2, library.Voices.Count);
        SavedVoiceSummaryViewModel omni = library.Voices.Single(row => row.Provider == "omnivoice");
        Assert.Equal("Narrator", omni.TitleText);
        Assert.Equal("1 of 2 clips usable", omni.SecondLineText);
        SavedVoiceSummaryViewModel phonon = library.Voices.Single(row => row.Provider == "phonon");
        Assert.Equal("Phonon — Cherie (French seductress)", phonon.TitleText);
        Assert.Equal("FR · female", phonon.SecondLineText);
        Assert.Equal("ZjWxok9oqU7f1lio.ba7a5a45", phonon.CatalogVoiceId);
    }

    [Fact]
    public async Task Phonon_detail_saves_the_json_and_seeds_the_note_under_the_internal_id()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, document) = CreateLibrary(dataRoot);
        string folder = WritePhononVoice(lifecycle.PhononAreaRoot);
        byte[] tensorBefore = File.ReadAllBytes(
            Path.Combine(folder, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"));

        await library.RefreshListAsync();
        await library.SelectVoiceAsync("phonon", "cherie");
        SavedVoiceViewModel detail = Selected(library);
        Assert.Equal("phonon", detail.Provider);
        Assert.True(detail.IsPhonon);
        Assert.False(detail.IsOmniVoice);
        Assert.Equal("ZjWxok9oqU7f1lio.ba7a5a45", detail.CatalogVoiceId);
        Assert.Equal("FR", detail.AccentCodeText);
        Assert.Empty(detail.Clips);
        detail.Name = "Cherie";
        detail.Note = "Breathy and low.";

        await library.SaveAsync();

        Assert.Equal(
            tensorBefore,
            File.ReadAllBytes(Path.Combine(folder, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors")));
        Assert.Equal(
            ["ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors", "voice.json"],
            Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "voice.json")));
        Assert.Equal("Cherie", saved.RootElement.GetProperty("name").GetString());
        Assert.Equal("FR", saved.RootElement.GetProperty("accent").GetString());
        Assert.Equal("Breathy and low.", saved.RootElement.GetProperty("note").GetString());
        Assert.Equal("Breathy and low.", document.NoteFor(new VoiceReference("phonon", "ZjWxok9oqU7f1lio.ba7a5a45")));
    }

    [Fact]
    public async Task Damaged_and_duplicate_phonon_folders_stay_listed_with_reasons()
    {
        string dataRoot = NewDataRoot();
        var (lifecycle, library, _, _, _) = CreateLibrary(dataRoot);
        string broken = Path.Combine(lifecycle.PhononAreaRoot, "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllBytes(Path.Combine(broken, "IdOne.ba7a5a45@300.safetensors"), [1]);
        File.WriteAllText(Path.Combine(broken, "voice.json"), "{oops");
        WritePhononVoice(lifecycle.PhononAreaRoot);
        WritePhononVoice(lifecycle.PhononAreaRoot, "twin");

        await library.RefreshListAsync();

        Assert.Equal(3, library.Voices.Count);
        Assert.Contains("voice.json", library.Voices.Single(row => row.VoiceId == "broken").ProblemReason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("duplicated", library.Voices.Single(row => row.VoiceId == "cherie").ProblemReason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("duplicated", library.Voices.Single(row => row.VoiceId == "twin").ProblemReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenVoicesFolder_opens_the_shared_voices_root()
    {
        string dataRoot = NewDataRoot();
        var opened = new List<string>();
        var (_, library, _, _, _) = CreateLibrary(
            dataRoot,
            openFolder: path =>
            {
                opened.Add(path);
                return true;
            });

        library.OpenVoicesFolderCommand.Execute(null);

        Assert.Equal([Path.Combine(Path.GetFullPath(dataRoot), "voices")], opened);
    }

    [Fact]
    public async Task Phonon_detail_preview_plays_through_the_shared_audition_and_stop_stops_it()
    {
        string dataRoot = NewDataRoot();
        var lifecycle = new VoiceLifecycle(dataRoot, TestSettings.Document(dataRoot), _ => { });
        WritePhononVoice(lifecycle.PhononAreaRoot);
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = PhononAudition(dataRoot, player);
        var library = new VoiceLibraryViewModel(
            lifecycle,
            player,
            audition: audition,
            refreshCatalogAsync: () => Task.CompletedTask);

        await library.SelectVoiceAsync("phonon", "cherie");
        await library.PreviewVoiceAsync();

        VoiceReference reference = new("phonon", "ZjWxok9oqU7f1lio.ba7a5a45");
        Assert.Equal(reference, audition.Playing);
        Assert.True(library.IsPreviewPlaying);
        string entry = Assert.Single(player.OpenedPaths);
        Assert.StartsWith(
            Path.Combine(dataRoot, "previews", "phonon") + Path.DirectorySeparatorChar,
            entry,
            StringComparison.Ordinal);

        library.PreviewVoiceCommand.Execute(null);

        Assert.Null(audition.Playing);
        Assert.False(library.IsPreviewPlaying);
        Assert.True(player.CloseCount >= 1);
    }

    [Fact]
    public async Task Leaving_the_detail_stops_the_shared_audition_preview()
    {
        string dataRoot = NewDataRoot();
        var lifecycle = new VoiceLifecycle(dataRoot, TestSettings.Document(dataRoot), _ => { });
        WritePhononVoice(lifecycle.PhononAreaRoot);
        var player = new ScriptedPreviewPlayer();
        PreviewAudition audition = PhononAudition(dataRoot, player);
        var library = new VoiceLibraryViewModel(
            lifecycle,
            player,
            audition: audition,
            refreshCatalogAsync: () => Task.CompletedTask);
        await library.SelectVoiceAsync("phonon", "cherie");
        await library.PreviewVoiceAsync();
        bool left = false;

        // The shell runs the leave action itself after a true return; the library runs it later
        // only when a dirty guard staged it.
        if (library.TryRequestLeave(() => left = true))
            left = true;

        Assert.True(left);
        Assert.Null(audition.Playing);
        Assert.True(player.CloseCount >= 1);
    }

    [Fact]
    public async Task Phonon_detail_preview_failure_lands_on_the_inline_failure_line()
    {
        string dataRoot = NewDataRoot();
        var lifecycle = new VoiceLifecycle(dataRoot, TestSettings.Document(dataRoot), _ => { });
        WritePhononVoice(lifecycle.PhononAreaRoot);
        var player = new ScriptedPreviewPlayer();
        var providers = new TtsProviderRegistry(new ScriptedProvider(
            new TtsCatalogResult([], "fixture-catalog-1", DateTimeOffset.UnixEpoch),
            (_, _, _) => throw new TtsFailedException("The worker refused.", TtsFailureKind.WorkerReported, null),
            ScriptedProviderDescriptions.Local("phonon")));
        var audition = new PreviewAudition(
            new PreviewStore(
                new PreviewCache(dataRoot), providers, CastingViewModel.PreviewSentence),
            providers,
            () => null,
            _ => SynthesisIdentity.UnpublishedRevision,
            new PreviewWorkPriority(),
            player,
            action => action());
        var library = new VoiceLibraryViewModel(
            lifecycle,
            player,
            audition: audition,
            refreshCatalogAsync: () => Task.CompletedTask);

        await library.SelectVoiceAsync("phonon", "cherie");
        await library.PreviewVoiceAsync();

        Assert.Contains("Voice preview failed", library.FailureText, StringComparison.Ordinal);
        Assert.Null(audition.Playing);
    }
}
