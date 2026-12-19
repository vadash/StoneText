using System.Text.Json;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>The saved-voice editing seam over real package folders.</summary>
public sealed class VoicePackageEditorTests
{
    private static string WorkedFolder(string area)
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
        return folder;
    }

    [Fact]
    public void Worked_example_lists_loads_edits_and_saves_end_to_end()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-worked");
        string folder = WorkedFolder(area);
        byte[] wavBefore = File.ReadAllBytes(Path.Combine(folder, "clip-000002.wav"));
        var editor = new VoicePackageEditor(area);

        VoicePackageSummary listed = Assert.Single(editor.List());
        Assert.Equal("narrator", listed.VoiceId);
        Assert.Equal("Narrator", listed.DisplayName);
        Assert.Equal(2, listed.TotalClips);

        VoicePackageEdit edit = editor.Load("narrator");
        Assert.Equal("Narrator", edit.Name);
        Assert.Equal(["clip-000002", "clip-000007"], edit.Clips.Select(clip => clip.Stem));
        Assert.Equal([0.2, 0.4], edit.Clips.Select(clip => clip.DurationSeconds));
        Assert.Equal("Hello.", edit.Clips[0].Transcript);
        Assert.NotNull(edit.Clips[1].ProblemReason);
        edit.Clips[0].Transcript = "Hello there.";
        edit.Clips[1].IsRemoved = true;

        VoicePackageSaveResult result = editor.Save(edit);

        Assert.Equal(folder, result.PackageDirectory);
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "voice.json")));
        Assert.Equal(
            ["accent", "gender", "name", "note", "provider", "schema_version"],
            saved.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name));
        Assert.Equal(2, saved.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal("Hello there.", File.ReadAllText(Path.Combine(folder, "clip-000002.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "clip-000007.wav")));
        Assert.False(File.Exists(Path.Combine(folder, "clip-000007.txt")));
        Assert.Equal(wavBefore, File.ReadAllBytes(Path.Combine(folder, "clip-000002.wav")));
        CustomVoiceAreaResult catalog = CustomVoiceCatalog.Read(area, "omnivoice");
        VoiceCatalogRecord record = Assert.Single(
            catalog.Records, voice => voice.Reference.VoiceId == "narrator");
        Assert.True(record.Available);
    }

    [Fact]
    public void Editing_metadata_and_transcripts_preserves_golden_clip_and_removing_it_clears_the_pointer()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-golden");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator",
              "gender": "female",
              "accent": "us",
              "note": "A warm voice.",
              "golden_clip": "clip-000002.wav"
            }
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000002.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Hello.");
        File.WriteAllBytes(Path.Combine(folder, "clip-000007.wav"), Pcm16Wav.Encode(new short[9600]));
        File.WriteAllText(Path.Combine(folder, "clip-000007.txt"), "Seven.");
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Name = "Renamed";
        edit.Clips[0].Transcript = "Hello there.";

        editor.Save(edit);

        using (JsonDocument preserved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "voice.json"))))
        {
            Assert.Equal("Renamed", preserved.RootElement.GetProperty("name").GetString());
            Assert.Equal("clip-000002.wav", preserved.RootElement.GetProperty("golden_clip").GetString());
        }

        edit.Clips[0].IsRemoved = true;
        editor.Save(edit);

        using JsonDocument cleared = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "voice.json")));
        Assert.False(cleared.RootElement.TryGetProperty("golden_clip", out _));
    }

    [Fact]
    public void Saving_a_custom_voice_preserves_its_age()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-age");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator",
              "gender": "female",
              "accent": "us",
              "age": "young",
              "note": "A warm voice."
            }
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000002.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Hello.");
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        Assert.Equal("young", edit.Age);
        edit.Name = "Renamed";

        editor.Save(edit);

        using JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "voice.json")));
        Assert.Equal("young", saved.RootElement.GetProperty("age").GetString());
        Assert.Equal("young", editor.Load("narrator").Age);
    }

    [Fact]
    public void Save_refuses_removing_the_last_usable_clip()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-last-clip");
        WorkedFolder(area);
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Clips[0].IsRemoved = true;
        edit.Clips[1].IsRemoved = true;

        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(() => editor.Save(edit));

        Assert.Contains("at least one", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(area, "narrator", "clip-000002.wav")));
    }

    [Fact]
    public void Missing_transcript_repairs_by_editing_text()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-repair");
        string folder = WorkedFolder(area);
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Clips[1].Transcript = "Repaired.";

        editor.Save(edit);

        Assert.Equal("Repaired.", File.ReadAllText(Path.Combine(folder, "clip-000007.txt")));
        Assert.Equal(2, editor.Load("narrator").Clips.Count(clip => !clip.IsRemoved));
    }

    [Fact]
    public void Blank_remaining_transcript_blocks_save()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-blank");
        WorkedFolder(area);
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Clips[0].Transcript = "   ";
        edit.Clips[1].IsRemoved = true;

        Assert.Throws<VoicePackageSaveException>(() => editor.Save(edit));
    }

    [Fact]
    public void Transcript_only_and_unreadable_rows_must_be_removed_before_save()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-unusable");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {"schema_version": 2, "provider": "omnivoice", "name": "Narrator"}
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000002.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Hello.");
        File.WriteAllText(Path.Combine(folder, "clip-000003.txt"), "Orphan.");
        File.WriteAllBytes(Path.Combine(folder, "clip-000004.wav"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(folder, "clip-000004.txt"), "Broken.");
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");

        Assert.Throws<VoicePackageSaveException>(() => editor.Save(edit));

        edit.Clips[1].IsRemoved = true;
        edit.Clips[2].IsRemoved = true;
        editor.Save(edit);

        Assert.False(File.Exists(Path.Combine(folder, "clip-000003.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "clip-000004.wav")));
        Assert.False(File.Exists(Path.Combine(folder, "clip-000004.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "clip-000002.wav")));
    }

    [Fact]
    public void External_change_needs_reload_or_overwrite()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-conflict");
        string folder = WorkedFolder(area);
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Clips[0].Transcript = "Hello there.";
        edit.Clips[1].IsRemoved = true;
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Outside.");

        VoicePackageConflictException conflict =
            Assert.Throws<VoicePackageConflictException>(() => editor.Save(edit));
        Assert.Contains("Reload", conflict.Message, StringComparison.OrdinalIgnoreCase);

        editor.Save(edit, overwriteExternalChanges: true);

        Assert.Equal("Hello there.", File.ReadAllText(Path.Combine(folder, "clip-000002.txt")));
    }

    [Fact]
    public void Wav_bytes_and_write_time_survive_save()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-wav-stable");
        string folder = WorkedFolder(area);
        string wav = Path.Combine(folder, "clip-000002.wav");
        byte[] wavBefore = File.ReadAllBytes(wav);
        DateTime wavTimeBefore = File.GetLastWriteTimeUtc(wav);
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Name = "Renamed";
        edit.Clips[0].Transcript = "Hello there.";
        edit.Clips[1].IsRemoved = true;

        editor.Save(edit);

        Assert.Equal(wavBefore, File.ReadAllBytes(wav));
        Assert.Equal(wavTimeBefore, File.GetLastWriteTimeUtc(wav));
    }

    [Fact]
    public void Unrelated_new_files_do_not_block_save()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-unrelated");
        string folder = WorkedFolder(area);
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Clips[0].Transcript = "Hello there.";
        edit.Clips[1].IsRemoved = true;
        File.WriteAllText(Path.Combine(folder, "cover.png"), "not-a-clip");

        editor.Save(edit);

        Assert.Equal("Hello there.", File.ReadAllText(Path.Combine(folder, "clip-000002.txt")));
    }

    [Fact]
    public void Duplicate_display_names_are_allowed()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-duplicate");
        WorkedFolder(area);
        string other = Path.Combine(area, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "voice.json"), """
            {"schema_version": 2, "provider": "omnivoice", "name": "Someone else"}
            """);
        File.WriteAllBytes(Path.Combine(other, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(other, "clip-000001.txt"), "Hi.");
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit otherEdit = editor.Load("other");
        otherEdit.Name = "Narrator";

        editor.Save(otherEdit);

        Assert.Equal("Narrator", editor.Load("other").Name);
        Assert.Equal("Narrator", editor.Load("narrator").Name);
    }

    [Fact]
    public void List_keeps_damaged_folders_visible_with_reasons()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-damaged");
        string folder = Path.Combine(area, "broken");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), "{oops");
        File.WriteAllBytes(Path.Combine(folder, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000001.txt"), "Hi.");
        var editor = new VoicePackageEditor(area);

        VoicePackageSummary listed = Assert.Single(editor.List());

        Assert.Equal("broken", listed.VoiceId);
        Assert.NotNull(listed.ProblemReason);
    }

    [Fact]
    public void Partial_save_retry_recognizes_its_own_completed_writes()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-retry");
        string folder = WorkedFolder(area);
        string second = Path.Combine(folder, "clip-000007.txt");
        File.WriteAllText(second, "Seven.");
        var editor = new VoicePackageEditor(area);
        VoicePackageEdit edit = editor.Load("narrator");
        edit.Clips[0].Transcript = "Hello there.";
        edit.Clips[1].Transcript = "Seven updated.";
        File.SetAttributes(second, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<VoicePackageSaveException>(() => editor.Save(edit));
        }
        finally
        {
            File.SetAttributes(second, FileAttributes.Normal);
        }

        VoicePackageSaveResult result = editor.Save(edit);

        Assert.Equal("Hello there.", File.ReadAllText(Path.Combine(folder, "clip-000002.txt")));
        Assert.Equal("Seven updated.", File.ReadAllText(second));
        Assert.Equal(folder, result.PackageDirectory);
    }

    private static string PhononFolder(string area, string folderName = "cherie") =>
        PhononFolder(area, folderName, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors", [1, 2, 3, 4]);

    private static string PhononFolder(string area, string folderName, string tensorName, byte[] tensorBytes)
    {
        string folder = Path.Combine(area, folderName);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, tensorName), tensorBytes);
        File.WriteAllText(
            Path.Combine(folder, "voice.json"),
            "{\"schema_version\": 2, \"provider\": \"phonon\", \"name\": \"Cherie (French seductress)\","
            + " \"gender\": \"female\", \"accent\": \"FR\", \"note\": \"A low, breathy voice.\"}");
        return folder;
    }

    [Fact]
    public void Phonon_list_reports_the_folder_key_the_internal_id_and_zero_clips()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-phonon-list");
        PhononFolder(area);
        var editor = new VoicePackageEditor(area, StoneText.App.Phonon.PhononProvider.ProviderId);

        VoicePackageSummary listed = Assert.Single(editor.List());

        Assert.Equal("cherie", listed.VoiceId);
        Assert.Equal("phonon", listed.Provider);
        Assert.Equal("ZjWxok9oqU7f1lio.ba7a5a45", listed.CatalogVoiceId);
        Assert.Equal("Cherie (French seductress)", listed.DisplayName);
        Assert.Equal("FR", listed.AccentCode);
        Assert.Equal(0, listed.TotalClips);
        Assert.Null(listed.ProblemReason);
    }

    [Fact]
    public void Phonon_load_and_save_round_trip_the_json_and_never_touch_the_tensor()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-phonon-save");
        string folder = PhononFolder(area);
        byte[] tensorBefore = File.ReadAllBytes(Path.Combine(folder, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"));
        var editor = new VoicePackageEditor(area, StoneText.App.Phonon.PhononProvider.ProviderId);

        VoicePackageEdit edit = editor.Load("cherie");
        Assert.Equal("phonon", edit.Provider);
        Assert.Equal("ZjWxok9oqU7f1lio.ba7a5a45", edit.CatalogVoiceId);
        Assert.Equal("FR", edit.AccentCode);
        Assert.Empty(edit.Clips);
        edit.Name = "Cherie";
        edit.Note = "Updated note.";

        editor.Save(edit);

        Assert.Equal(tensorBefore, File.ReadAllBytes(Path.Combine(folder, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors")));
        Assert.Equal(
            ["ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors", "voice.json"],
            Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "voice.json")));
        Assert.Equal(2, saved.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal("phonon", saved.RootElement.GetProperty("provider").GetString());
        Assert.Equal("Cherie", saved.RootElement.GetProperty("name").GetString());
        Assert.Equal("FR", saved.RootElement.GetProperty("accent").GetString());
        Assert.Equal("Updated note.", saved.RootElement.GetProperty("note").GetString());
        VoicePackageEdit reloaded = editor.Load("cherie");
        Assert.Equal("Cherie", reloaded.Name);
        Assert.Equal("FR", reloaded.AccentCode);
        Assert.Equal("Updated note.", reloaded.Note);
    }

    [Fact]
    public void Phonon_save_refuses_an_accent_that_is_not_two_uppercase_letters()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-phonon-accent");
        string folder = PhononFolder(area);
        var editor = new VoicePackageEditor(area, StoneText.App.Phonon.PhononProvider.ProviderId);
        VoicePackageEdit edit = editor.Load("cherie");
        edit.Name = "Cherie";
        edit.AccentCode = "fr";

        Assert.Throws<VoicePackageSaveException>(() => editor.Save(edit));

        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "voice.json")));
        Assert.Equal("Cherie (French seductress)", saved.RootElement.GetProperty("name").GetString());
        Assert.Equal("FR", saved.RootElement.GetProperty("accent").GetString());
    }

    [Fact]
    public void Phonon_damaged_and_duplicate_folders_stay_listed_with_reasons()
    {
        string area = WorkPaths.NewCaseDirectory("voice-edit-phonon-damage");
        string broken = Path.Combine(area, "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllBytes(Path.Combine(broken, "IdOne.ba7a5a45@300.safetensors"), [1]);
        File.WriteAllText(Path.Combine(broken, "voice.json"), "{oops");
        PhononFolder(area, "twin-one", "Shared.ba7a5a45@300.safetensors", [1]);
        PhononFolder(area, "twin-two", "Shared.ba7a5a45@300.safetensors", [1]);
        var editor = new VoicePackageEditor(area, StoneText.App.Phonon.PhononProvider.ProviderId);

        IReadOnlyList<VoicePackageSummary> listed = editor.List();

        Assert.Equal(3, listed.Count);
        VoicePackageSummary damage = Assert.Single(listed, row => row.VoiceId == "broken");
        Assert.Contains("voice.json", damage.ProblemReason, StringComparison.OrdinalIgnoreCase);
        foreach (VoicePackageSummary twin in listed.Where(row => row.VoiceId.StartsWith("twin", StringComparison.Ordinal)))
            Assert.Contains("duplicated", twin.ProblemReason, StringComparison.OrdinalIgnoreCase);
    }
}
