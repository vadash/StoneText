using StoneText.App.Persistence;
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
/// The save-time note seed at the shell seam: a successful save records the packaged note in the
/// configuration under the saved package slug, and a cleared note removes it.
/// </summary>
public sealed class VoiceSaveNoteSeedTests
{
    private static List<ReferenceClip> Clips() => Enumerable.Range(0, 3)
        .Select(i => new ReferenceClip(i, i * 6.0, 6.0, $"clip {i} transcript"))
        .ToList();

    private static MainWindowViewModel Shell(
        BookWorkflow workflow,
        ConfigDocument document,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>> save)
    {
        var words = new List<SttProtocol.SttWord> { new("alpha.", 0.0, 6.0) };
        return new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            document,
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words),
            slice: _ => Clips(),
            save: save);
    }

    [Fact]
    public async Task A_successful_save_seeds_the_config_note_under_the_package_slug()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-note-seed");
        var workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        var document = TestSettings.Document(caseDirectory);
        var model = Shell(workflow, document, (arguments, _) => Task.FromResult(new VoicePackageSaveResult(
            Path.Combine(caseDirectory, "area", "test-voice"),
            Path.Combine(caseDirectory, "area", "test-voice", "voice.json"), [])));
        model.ShowVoiceCommand.Execute(null);
        await model.DropAsync([Path.Combine(caseDirectory, "chapter.mp3")]);
        await model.VoiceTranscription;
        model.Voice.VoiceName = "Test Voice";
        model.Voice.VoiceNote = "Warm and steady.";
        model.Voice.ToggleVoiceKeepCommand.Execute(0);
        model.Voice.ToggleVoiceKeepCommand.Execute(1);
        model.Voice.SetVoiceGoldenCommand.Execute(2);

        model.Voice.SaveVoiceCommand.Execute(null);
        await model.Voice.VoiceSave;

        Assert.Equal(
            "Warm and steady.",
            document.NoteFor(new VoiceReference("omnivoice", "test-voice")));
    }

    [Fact]
    public async Task An_empty_note_seeds_nothing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-note-seed-empty");
        var workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        var document = TestSettings.Document(caseDirectory);
        var model = Shell(workflow, document, (arguments, _) => Task.FromResult(new VoicePackageSaveResult(
            Path.Combine(caseDirectory, "area", "test-voice"),
            Path.Combine(caseDirectory, "area", "test-voice", "voice.json"), [])));
        model.ShowVoiceCommand.Execute(null);
        await model.DropAsync([Path.Combine(caseDirectory, "chapter.mp3")]);
        await model.VoiceTranscription;
        model.Voice.VoiceName = "Test Voice";
        model.Voice.VoiceNote = "   ";
        model.Voice.ToggleVoiceKeepCommand.Execute(0);
        model.Voice.ToggleVoiceKeepCommand.Execute(1);
        model.Voice.SetVoiceGoldenCommand.Execute(2);

        model.Voice.SaveVoiceCommand.Execute(null);
        await model.Voice.VoiceSave;

        Assert.Null(document.NoteFor(new VoiceReference("omnivoice", "test-voice")));
    }

    [Fact]
    public async Task Resaving_with_a_cleared_note_removes_the_config_note()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-note-seed-resave");
        var workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        var document = TestSettings.Document(caseDirectory);
        var model = Shell(workflow, document, (arguments, _) => Task.FromResult(new VoicePackageSaveResult(
            Path.Combine(caseDirectory, "area", "test-voice"),
            Path.Combine(caseDirectory, "area", "test-voice", "voice.json"), [])));
        model.ShowVoiceCommand.Execute(null);
        await model.DropAsync([Path.Combine(caseDirectory, "chapter.mp3")]);
        await model.VoiceTranscription;
        model.Voice.VoiceName = "Test Voice";
        model.Voice.VoiceNote = "Warm and steady.";
        model.Voice.ToggleVoiceKeepCommand.Execute(0);
        model.Voice.ToggleVoiceKeepCommand.Execute(1);
        model.Voice.SetVoiceGoldenCommand.Execute(2);

        model.Voice.SaveVoiceCommand.Execute(null);
        await model.Voice.VoiceSave;
        Assert.Equal(
            "Warm and steady.",
            document.NoteFor(new VoiceReference("omnivoice", "test-voice")));

        model.Voice.VoiceNote = "   ";
        model.Voice.SaveVoiceCommand.Execute(null);
        await model.Voice.VoiceSave;

        Assert.Null(document.NoteFor(new VoiceReference("omnivoice", "test-voice")));
    }

    [Fact]
    public async Task A_note_box_edit_during_the_save_still_seeds_the_packaged_note()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-note-seed-midsave");
        var workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        var document = TestSettings.Document(caseDirectory);
        VoiceSaveArguments? captured = null;
        MainWindowViewModel? model = null;
        model = Shell(workflow, document, (arguments, _) =>
        {
            captured = arguments;
            model!.Voice.VoiceNote = "Edited mid-save.";
            return Task.FromResult(new VoicePackageSaveResult(
                Path.Combine(caseDirectory, "area", "test-voice"),
                Path.Combine(caseDirectory, "area", "test-voice", "voice.json"), []));
        });
        model.ShowVoiceCommand.Execute(null);
        await model.DropAsync([Path.Combine(caseDirectory, "chapter.mp3")]);
        await model.VoiceTranscription;
        model.Voice.VoiceName = "Test Voice";
        model.Voice.VoiceNote = "Packaged note.";
        model.Voice.ToggleVoiceKeepCommand.Execute(0);
        model.Voice.ToggleVoiceKeepCommand.Execute(1);
        model.Voice.SetVoiceGoldenCommand.Execute(2);

        model.Voice.SaveVoiceCommand.Execute(null);
        await model.Voice.VoiceSave;

        Assert.Equal("Packaged note.", captured?.Note);
        Assert.Equal(
            "Packaged note.",
            document.NoteFor(new VoiceReference("omnivoice", "test-voice")));
    }
}
