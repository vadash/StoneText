using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The voice lifecycle module at the unit seam: the save request build carries every voice
/// identity field into the provider area, and the note seed records the packaged note under the
/// saved voice folder.
/// </summary>
public sealed class VoiceLifecycleTests
{
    private static VoiceSaveArguments Arguments(string note = "Warm and steady.") =>
        new(
            Path.Combine("work", "chapter.mp3"),
            [
                new VoicePackageClip(0, 0.0, 6.0, "clip 0 transcript", true),
                new VoicePackageClip(1, 6.0, 6.2, "clip 1 transcript", false),
            ],
            "Test Voice",
            VoiceGender.Female,
            VoiceAccent.Uk,
            note);

    private static (VoiceLifecycle Lifecycle, ConfigDocument Document) Harness(
        string caseDirectory, List<string> failures)
    {
        var document = TestSettings.Document(caseDirectory);
        var lifecycle = new VoiceLifecycle(Path.Combine(caseDirectory, "data"), document, failures.Add);
        return (lifecycle, document);
    }

    [Fact]
    public void BuildSaveRequest_carries_every_field_into_the_provider_area()
    {
        string work = WorkPaths.NewCaseDirectory("voice-lifecycle-request");
        string dataRoot = Path.Combine(work, "data");

        VoicePackageRequest request = VoiceLifecycle.BuildSaveRequest(dataRoot, Arguments());

        Assert.Equal(Path.Combine("work", "chapter.mp3"), request.SourcePath);
        Assert.Equal(
            ["clip 0 transcript", "clip 1 transcript"],
            request.KeptClips.Select(clip => clip.Transcript));
        Assert.Equal([true, false], request.KeptClips.Select(clip => clip.IsGolden));
        Assert.Equal("Test Voice", request.Name);
        Assert.Equal(VoiceGender.Female, request.Gender);
        Assert.Equal(VoiceAccent.Uk, request.Accent);
        Assert.Equal("Warm and steady.", request.Note);
        Assert.Equal("omnivoice", request.Provider);
        Assert.Equal(VoiceLifecycle.AreaRootFor(dataRoot), request.DestinationRoot);
    }

    [Fact]
    public void AreaRootFor_nests_the_provider_area_under_the_data_root()
    {
        string work = WorkPaths.NewCaseDirectory("voice-lifecycle-area");
        string dataRoot = Path.Combine(work, "data");

        Assert.Equal(
            Path.Combine(Path.GetFullPath(dataRoot), "voices", "omnivoice"),
            VoiceLifecycle.AreaRootFor(dataRoot));
    }

    [Fact]
    public void SeedSavedVoiceNote_records_the_packaged_note_under_the_voice_folder()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-seed");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, ConfigDocument document) = Harness(caseDirectory, failures);
        string package = Path.Combine(caseDirectory, "area", "test-voice");

        lifecycle.SeedSavedVoiceNote(
            new VoicePackageSaveResult(package, Path.Combine(package, "voice.json"), [], "omnivoice", "test-voice"),
            "Warm and steady.");

        Assert.Equal(
            "Warm and steady.",
            document.NoteFor(new VoiceReference("omnivoice", "test-voice")));
        Assert.Empty(failures);
    }

    [Fact]
    public void SeedSavedVoiceNote_with_a_cleared_note_removes_the_config_note()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-reseed");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, ConfigDocument document) = Harness(caseDirectory, failures);
        string package = Path.Combine(caseDirectory, "area", "test-voice");
        var saved = new VoicePackageSaveResult(package, Path.Combine(package, "voice.json"), [], "omnivoice", "test-voice");

        lifecycle.SeedSavedVoiceNote(saved, "Warm and steady.");
        lifecycle.SeedSavedVoiceNote(saved, "   ");

        Assert.Null(document.NoteFor(new VoiceReference("omnivoice", "test-voice")));
        Assert.Empty(failures);
    }

    [Fact]
    public void SeedSavedVoiceNote_with_an_empty_slug_writes_nothing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-empty-slug");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, _) = Harness(caseDirectory, failures);

        lifecycle.SeedSavedVoiceNote(new VoicePackageSaveResult("", "", [], "omnivoice", null), "Warm and steady.");

        Assert.Empty(failures);
    }

    [Fact]
    public void SaveVoicePackage_saves_through_the_area_editor_and_seeds_the_note()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-edit-save");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, ConfigDocument document) = Harness(caseDirectory, failures);
        string folder = Path.Combine(lifecycle.AreaRoot, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {"schema_version": 2, "provider": "omnivoice", "name": "Narrator"}
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000001.txt"), "Hello.");
        VoicePackageEdit edit = lifecycle.SavedVoiceEditor.Load("narrator");
        edit.Note = "Warm and steady.";
        edit.Clips[0].Transcript = "Hello there.";

        VoicePackageSaveResult result = lifecycle.SaveVoicePackage(edit);

        Assert.Equal(folder, result.PackageDirectory);
        Assert.Equal("Hello there.", File.ReadAllText(Path.Combine(folder, "clip-000001.txt")));
        Assert.Equal(
            "Warm and steady.",
            document.NoteFor(new VoiceReference("omnivoice", "narrator")));
        Assert.Empty(failures);
    }

    [Fact]
    public void SaveVoicePackage_with_a_cleared_note_removes_the_config_note()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-edit-clear");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, ConfigDocument document) = Harness(caseDirectory, failures);
        string folder = Path.Combine(lifecycle.AreaRoot, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {"schema_version": 2, "provider": "omnivoice", "name": "Narrator"}
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000001.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000001.txt"), "Hello.");
        VoicePackageEdit edit = lifecycle.SavedVoiceEditor.Load("narrator");
        edit.Note = "Warm and steady.";
        lifecycle.SaveVoicePackage(edit);
        VoicePackageEdit cleared = lifecycle.SavedVoiceEditor.Load("narrator");
        cleared.Note = "   ";

        lifecycle.SaveVoicePackage(cleared);

        Assert.Null(document.NoteFor(new VoiceReference("omnivoice", "narrator")));
        Assert.Empty(failures);
    }

    private static string WritePhononVoice(string area)
    {
        string folder = Path.Combine(area, "cherie");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"), [1, 2, 3]);
        File.WriteAllText(
            Path.Combine(folder, "voice.json"),
            "{\"schema_version\": 2, \"provider\": \"phonon\", \"name\": \"Cherie (French seductress)\","
            + " \"gender\": \"female\", \"accent\": \"FR\", \"note\": \"A low, breathy voice.\"}");
        return folder;
    }

    [Fact]
    public void PhononAreaRootFor_nests_the_phonon_area_under_the_data_root()
    {
        string work = WorkPaths.NewCaseDirectory("voice-lifecycle-phonon-area");
        string dataRoot = Path.Combine(work, "data");

        Assert.Equal(
            Path.Combine(Path.GetFullPath(dataRoot), "voices", "phonon"),
            VoiceLifecycle.PhononAreaRootFor(dataRoot));
    }

    [Fact]
    public void VoicesRoot_names_the_shared_voices_folder_both_areas_live_under()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-voices-root");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, _) = Harness(caseDirectory, failures);

        Assert.Equal(Path.Combine(Path.GetFullPath(Path.Combine(caseDirectory, "data")), "voices"), lifecycle.VoicesRoot);
    }

    [Fact]
    public void ListSavedVoices_combines_both_provider_areas()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-list-both");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, _) = Harness(caseDirectory, failures);
        string omni = Path.Combine(lifecycle.AreaRoot, "narrator");
        Directory.CreateDirectory(omni);
        File.WriteAllText(
            Path.Combine(omni, "voice.json"),
            "{\"schema_version\": 2, \"provider\": \"omnivoice\", \"name\": \"Narrator\"}");
        WritePhononVoice(lifecycle.PhononAreaRoot);

        IReadOnlyList<VoicePackageSummary> listed = lifecycle.ListSavedVoices();

        Assert.Equal(
            [("narrator", "omnivoice", "narrator"), ("cherie", "phonon", "ZjWxok9oqU7f1lio.ba7a5a45")],
            listed.Select(row => (row.VoiceId, row.Provider, row.CatalogVoiceId)).ToArray());
    }

    [Fact]
    public void LoadSavedVoice_routes_by_provider_to_the_matching_editor()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-load-route");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, _) = Harness(caseDirectory, failures);
        WritePhononVoice(lifecycle.PhononAreaRoot);

        VoicePackageEdit edit = lifecycle.LoadSavedVoice("phonon", "cherie");

        Assert.Equal("phonon", edit.Provider);
        Assert.Equal("ZjWxok9oqU7f1lio.ba7a5a45", edit.CatalogVoiceId);
        Assert.Equal("FR", edit.AccentCode);
    }

    [Fact]
    public void SaveVoicePackage_seeds_the_phonon_note_under_the_internal_voice_id()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-phonon-seed");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, ConfigDocument document) = Harness(caseDirectory, failures);
        WritePhononVoice(lifecycle.PhononAreaRoot);
        byte[] tensorBefore = File.ReadAllBytes(
            Path.Combine(lifecycle.PhononAreaRoot, "cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors"));
        VoicePackageEdit edit = lifecycle.LoadSavedVoice("phonon", "cherie");
        edit.Note = "Breathy and low.";

        lifecycle.SaveVoicePackage(edit);

        Assert.Equal("Breathy and low.", document.NoteFor(new VoiceReference("phonon", "ZjWxok9oqU7f1lio.ba7a5a45")));
        Assert.Null(document.NoteFor(new VoiceReference("phonon", "cherie")));
        Assert.Equal(
            tensorBefore,
            File.ReadAllBytes(Path.Combine(lifecycle.PhononAreaRoot, "cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors")));
        Assert.Empty(failures);
    }
}
