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
/// Voice file exchange wiring at the view-model seam: export moves the most recently saved
/// package through a save picker, import restores a .stonevoice file as a working voice, and
/// a cancelled picker changes nothing.
/// </summary>
public sealed class VoiceExchangeWiringTests
{
    private static List<ReferenceClip> Clips() => Enumerable.Range(0, 3)
        .Select(i => new ReferenceClip(i, i * 6.0, 6.0, $"clip {i} transcript"))
        .ToList();

    private static (MainWindowViewModel Model, string Work, string Package) SavedModel(string label)
    {
        string work = WorkPaths.NewCaseDirectory(label);
        string dataRoot = Path.Combine(work, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot);
        string package = WriteSourcePackage(Path.Combine(work, "my-voice"));
        var words = new List<SttProtocol.SttWord> { new("alpha.", 0.0, 6.0) };
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words),
            slice: _ => Clips(),
            save: (_, _) => Task.FromResult(new VoicePackageSaveResult(
                package, Path.Combine(package, "voice.json"), [])));
        model.ShowVoiceCommand.Execute(null);
        return (model, work, package);
    }

    private static MainWindowViewModel FreshModel(string label, out string work, out string dataRoot)
    {
        work = WorkPaths.NewCaseDirectory(label);
        dataRoot = Path.Combine(work, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot);
        var words = new List<SttProtocol.SttWord> { new("alpha.", 0.0, 6.0) };
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>(words),
            slice: _ => Clips());
        model.ShowVoiceCommand.Execute(null);
        return model;
    }

    private static async Task SaveVoiceAsync(MainWindowViewModel model, string work)
    {
        await model.DropAsync([Path.Combine(work, "chapter.mp3")]);
        await model.VoiceTranscription;
        model.Voice.ToggleVoiceKeepCommand.Execute(0);
        model.Voice.ToggleVoiceKeepCommand.Execute(1);
        model.Voice.VoiceName = "My Voice";
        model.Voice.SetVoiceGoldenCommand.Execute(2);
        model.Voice.SaveVoiceCommand.Execute(null);
        await model.Voice.VoiceSave;
    }

    [Fact]
    public async Task Export_writes_the_saved_package_and_names_it_on_the_stage_line()
    {
        (MainWindowViewModel model, string work, _) = SavedModel("voice-exchange-export");
        Assert.False(model.VoiceExportCommand.CanExecute(null));
        await SaveVoiceAsync(model, work);
        string exportPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        model.PickVoiceExportPath = () => exportPath;

        Assert.True(model.VoiceExportCommand.CanExecute(null));
        model.VoiceExportCommand.Execute(null);

        Assert.True(File.Exists(exportPath));
        Assert.Equal($"Exported my-voice to {exportPath}.", model.Voice.VoiceStageText);
        Assert.False(model.Voice.HasVoiceFailure);
    }

    [Fact]
    public void Import_restores_the_voice_and_names_it_on_the_stage_line()
    {
        MainWindowViewModel model = FreshModel("voice-exchange-import", out string work, out string dataRoot);
        Assert.False(model.VoiceImportCommand.CanExecute(null));
        string source = WriteSourcePackage(Path.Combine(work, "source"));
        string exportPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        VoiceFileExchange.Export(source, exportPath);
        model.PickVoiceImportPath = () => new[] { exportPath };

        Assert.True(model.VoiceImportCommand.CanExecute(null));
        model.VoiceImportCommand.Execute(null);

        string area = Path.Combine(dataRoot, "voices", "omnivoice");
        VoiceCatalogRecord record = Assert.Single(CustomVoiceCatalog.Read(area, "omnivoice").Records);
        Assert.Equal(new VoiceReference("omnivoice", "my-voice"), record.Reference);
        Assert.Equal("My Voice", record.DisplayName);
        Assert.True(record.Available);
        Assert.Equal($"Imported My Voice from {exportPath}.", model.Voice.VoiceStageText);
        Assert.False(model.Voice.HasVoiceFailure);
    }

    [Fact]
    public async Task A_cancelled_export_pick_changes_nothing()
    {
        (MainWindowViewModel model, string work, _) = SavedModel("voice-exchange-export-cancel");
        await SaveVoiceAsync(model, work);
        string stage = model.Voice.VoiceStageText;
        model.PickVoiceExportPath = () => null;

        model.VoiceExportCommand.Execute(null);

        Assert.Equal(stage, model.Voice.VoiceStageText);
        Assert.False(model.Voice.HasVoiceFailure);
        Assert.Equal("", model.Voice.VoiceFailureText);
    }

    [Fact]
    public void A_cancelled_import_pick_changes_nothing()
    {
        MainWindowViewModel model = FreshModel("voice-exchange-import-cancel", out _, out _);
        model.PickVoiceImportPath = () => null;

        model.VoiceImportCommand.Execute(null);

        Assert.Equal("", model.Voice.VoiceStageText);
        Assert.False(model.Voice.HasVoiceFailure);
        Assert.Equal("", model.Voice.VoiceFailureText);
    }

    [Fact]
    public void A_malformed_import_names_the_path_and_imports_nothing()
    {
        MainWindowViewModel model = FreshModel("voice-exchange-import-bad", out string work, out string dataRoot);
        string importPath = Path.Combine(work, "broken" + VoiceFileExchange.FileExtension);
        File.WriteAllText(importPath, "this is not a voice file");
        model.PickVoiceImportPath = () => new[] { importPath };

        model.VoiceImportCommand.Execute(null);

        Assert.StartsWith(importPath, model.Voice.VoiceFailureText, StringComparison.Ordinal);
        string area = Path.Combine(dataRoot, "voices", "omnivoice");
        Assert.Empty(Directory.GetDirectories(area));
    }

    [Fact]
    public void Import_restores_two_voices_and_names_both_on_the_stage_line()
    {
        MainWindowViewModel model = FreshModel("voice-exchange-import-two", out string work, out string dataRoot);
        string first = WriteSourcePackage(Path.Combine(work, "first"));
        string second = WriteSourcePackage(Path.Combine(work, "second"));
        string metadataPath = Path.Combine(second, "voice.json");
        string metadata = File.ReadAllText(metadataPath);
        metadata = metadata.Replace("my-voice", "second-voice", StringComparison.Ordinal);
        metadata = metadata.Replace("My Voice", "Second Voice", StringComparison.Ordinal);
        File.WriteAllText(metadataPath, metadata);
        string firstPath = Path.Combine(work, "first" + VoiceFileExchange.FileExtension);
        string secondPath = Path.Combine(work, "second" + VoiceFileExchange.FileExtension);
        VoiceFileExchange.Export(first, firstPath);
        VoiceFileExchange.Export(second, secondPath);
        model.PickVoiceImportPath = () => new[] { firstPath, secondPath };

        model.VoiceImportCommand.Execute(null);

        string area = Path.Combine(dataRoot, "voices", "omnivoice");
        IReadOnlyList<VoiceCatalogRecord> records = CustomVoiceCatalog.Read(area, "omnivoice").Records;
        Assert.Equal(2, records.Count);
        Assert.Contains(records, record => record.DisplayName == "My Voice");
        Assert.Contains(records, record => record.DisplayName == "Second Voice");
        Assert.Equal("Imported 2 voices: My Voice, Second Voice.", model.Voice.VoiceStageText);
        Assert.False(model.Voice.HasVoiceFailure);
    }

    [Fact]
    public void A_partially_failed_import_keeps_the_good_voice_and_names_the_bad_path()
    {
        MainWindowViewModel model = FreshModel("voice-exchange-import-partial", out string work, out string dataRoot);
        string source = WriteSourcePackage(Path.Combine(work, "source"));
        string goodPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        VoiceFileExchange.Export(source, goodPath);
        string badPath = Path.Combine(work, "broken" + VoiceFileExchange.FileExtension);
        File.WriteAllText(badPath, "this is not a voice file");
        model.PickVoiceImportPath = () => new[] { goodPath, badPath };

        model.VoiceImportCommand.Execute(null);

        string area = Path.Combine(dataRoot, "voices", "omnivoice");
        VoiceCatalogRecord record = Assert.Single(CustomVoiceCatalog.Read(area, "omnivoice").Records);
        Assert.Equal(new VoiceReference("omnivoice", "my-voice"), record.Reference);
        Assert.Contains("My Voice", model.Voice.VoiceStageText, StringComparison.Ordinal);
        Assert.StartsWith(badPath, model.Voice.VoiceFailureText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_export_names_the_path_and_reaches_the_bottom_line()
    {
        (MainWindowViewModel model, string work, string package) = SavedModel("voice-exchange-export-bad");
        await SaveVoiceAsync(model, work);
        Directory.Delete(package, recursive: true);
        string exportPath = Path.Combine(work, "my-voice" + VoiceFileExchange.FileExtension);
        model.PickVoiceExportPath = () => exportPath;

        model.VoiceExportCommand.Execute(null);

        Assert.StartsWith(exportPath, model.Voice.VoiceFailureText, StringComparison.Ordinal);
        model.ShowBookCommand.Execute(null);
        Assert.Contains(exportPath, model.BottomStatusText, StringComparison.Ordinal);
        Assert.Contains("Voice", model.BottomStatusText, StringComparison.Ordinal);
    }

    private static string WriteSourcePackage(string packageDirectory)
    {
        Directory.CreateDirectory(packageDirectory);
        File.WriteAllText(Path.Combine(packageDirectory, "voice.json"), """
            {
              "schema_version": 1,
              "id": "my-voice",
              "provider": "omnivoice",
              "name": "My Voice",
              "gender": "female",
              "accent": "us",
              "note": "A warm narrator.",
              "built_in": false,
              "clips": [
                {"index": 0, "start": 0.0, "duration": 6.0, "transcript": "hello world, this is the golden clip.", "golden": true, "file": "clip-000000.wav"},
                {"index": 1, "start": 6.0, "duration": 6.2, "transcript": "the second clip carries on here.", "golden": false, "file": "clip-000001.wav"}
              ]
            }
            """);
        File.WriteAllBytes(Path.Combine(packageDirectory, "clip-000000.wav"), [1, 2, 3, 4, 5]);
        File.WriteAllText(Path.Combine(packageDirectory, "clip-000000.txt"), "hello world, this is the golden clip.");
        File.WriteAllBytes(Path.Combine(packageDirectory, "clip-000001.wav"), [6, 7, 8]);
        File.WriteAllText(Path.Combine(packageDirectory, "clip-000001.txt"), "the second clip carries on here.");
        return packageDirectory;
    }
}
