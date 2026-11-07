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
/// saved package slug while tracking the most recent package for export.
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
    public void SeedSavedVoiceNote_records_the_packaged_note_and_tracks_the_package()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-seed");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, ConfigDocument document) = Harness(caseDirectory, failures);
        string package = Path.Combine(caseDirectory, "area", "test-voice");

        lifecycle.SeedSavedVoiceNote(
            new VoicePackageSaveResult(package, Path.Combine(package, "voice.json"), []),
            "Warm and steady.");

        Assert.Equal(package, lifecycle.LastSavedVoicePackage);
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
        var saved = new VoicePackageSaveResult(package, Path.Combine(package, "voice.json"), []);

        lifecycle.SeedSavedVoiceNote(saved, "Warm and steady.");
        lifecycle.SeedSavedVoiceNote(saved, "   ");

        Assert.Equal(package, lifecycle.LastSavedVoicePackage);
        Assert.Null(document.NoteFor(new VoiceReference("omnivoice", "test-voice")));
        Assert.Empty(failures);
    }

    [Fact]
    public void SeedSavedVoiceNote_with_an_empty_slug_tracks_nothing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-lifecycle-empty-slug");
        var failures = new List<string>();
        (VoiceLifecycle lifecycle, _) = Harness(caseDirectory, failures);

        lifecycle.SeedSavedVoiceNote(new VoicePackageSaveResult("", "", []), "Warm and steady.");

        Assert.Null(lifecycle.LastSavedVoicePackage);
        Assert.Empty(failures);
    }
}
