using System.Windows.Input;
using StoneText.App.Bootstrap;

namespace StoneText.App.ViewModels;

/// <summary>
/// Voice ingress, review, and file exchange: the drop gate the existing drop funnel reaches while
/// the Voice screen is active, the browse command the view injects its audio picker into, and the
/// export/import pair the view injects its voice file pickers into. Accepting one allow-listed
/// file holds its path and starts its transcription; the review rows publish when it lands.
/// Export moves the most recently saved package as one .stonevoice file; import restores one back
/// under the custom voice area as a working voice.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private Task _voiceTranscription = Task.CompletedTask;

    /// <summary>
    /// The most recently saved voice package folder in this session, or null before the first
    /// save lands. Export moves this package rather than the name box slug, so the file always
    /// matches a package the save wrote.
    /// </summary>
    private string? _lastSavedVoicePackage;

    /// <summary>Set by the view; returns the picked chapter audio path or null when cancelled.</summary>
    public Func<string?>? PickVoiceAudioPath { get; set; }

    /// <summary>Browses for one chapter audio file; enabled once the view injects its picker.</summary>
    public ICommand VoiceAudioCommand { get; }

    /// <summary>Set by the view; returns the picked voice export path or null when cancelled.</summary>
    public Func<string?>? PickVoiceExportPath { get; set; }

    /// <summary>Set by the view; returns the picked voice import path or null when cancelled.</summary>
    public Func<string?>? PickVoiceImportPath { get; set; }

    /// <summary>Exports the most recently saved voice package; enabled once a save lands and the view injects its picker.</summary>
    public ICommand VoiceExportCommand { get; }

    /// <summary>Imports one voice file as a working voice; enabled once the view injects its picker.</summary>
    public ICommand VoiceImportCommand { get; }

    /// <summary>The in-flight Voice transcription, for tests to await; completed when idle.</summary>
    internal Task VoiceTranscription => _voiceTranscription;

    /// <summary>
    /// The Voice drop gate: one allow-listed chapter audio file is held by path, and every
    /// other payload is refused on the Voice line with the allow-list named. The live book
    /// never moves.
    /// </summary>
    private void DropVoice(IReadOnlyList<string> paths)
    {
        if (VoiceViewModel.RefusalFor(paths) is { } refusal)
        {
            Voice.Refuse(refusal);
            return;
        }
        StartVoiceTranscription(paths[0]);
    }

    /// <summary>
    /// The one Voice browse entry. A null path is a cancelled picker and changes nothing,
    /// exactly like the EPUB entry. The Voice gate holds an allow-listed file and refuses the
    /// rest with the allow-list line, keeping the held file.
    /// </summary>
    internal void RequestVoiceAudio()
    {
        if (PickVoiceAudioPath is not { } pick)
            return;
        if (pick() is not { } path)
            return;
        if (VoiceViewModel.RefusalFor([path]) is { } refusal)
        {
            Voice.Refuse(refusal);
            return;
        }
        StartVoiceTranscription(path);
    }

    /// <summary>
    /// The voice export entry. A null picker or path is a cancelled picker and changes nothing,
    /// exactly like the audio entry; with no saved package in this session there is nothing to
    /// move, so that stays silent too. A failure refuses the Voice line verbatim with the picked
    /// path first, which the existing failure path also sends to the bottom line.
    /// </summary>
    internal void ExportVoice()
    {
        if (PickVoiceExportPath is not { } pick)
            return;
        if (pick() is not { } path)
            return;
        if (_lastSavedVoicePackage is not { } package)
            return;
        try
        {
            StoneText.App.Voice.VoiceFileExchange.Export(package, path);
        }
        catch (Voice.VoicePackageSaveException failure)
        {
            Voice.Refuse(failure.Message);
            return;
        }
        catch (Exception failure)
        {
            Voice.Refuse(failure.Message);
            return;
        }
        string slug = Path.GetFileName(package.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Voice.ReportStage($"Exported {slug} to {path}.");
    }

    /// <summary>
    /// The voice import entry. A null picker or path is a cancelled picker and changes nothing,
    /// exactly like the audio entry. The file restores under the OmniVoice custom voice area, so
    /// the merged catalog offers it as a working voice; its packaged note seeds the configuration
    /// through the save path. A malformed file refuses the Voice line verbatim with the picked
    /// path first and imports nothing.
    /// </summary>
    internal void ImportVoice()
    {
        if (PickVoiceImportPath is not { } pick)
            return;
        if (pick() is not { } path)
            return;
        string restored;
        try
        {
            restored = StoneText.App.Voice.VoiceFileExchange.Import(path, VoiceAreaRoot);
        }
        catch (Voice.VoicePackageSaveException failure)
        {
            Voice.Refuse(failure.Message);
            return;
        }
        catch (Exception failure)
        {
            Voice.Refuse(failure.Message);
            return;
        }
        string id = Path.GetFileName(restored.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var record = StoneText.App.Voice.CustomVoiceCatalog.Read(VoiceAreaRoot, OmniVoice.OmniVoiceProvider.ProviderId).Records.FirstOrDefault(candidate => candidate.Reference.VoiceId == id);
        SeedSavedVoiceNote(new StoneText.App.Voice.VoicePackageSaveResult(restored, Path.Combine(restored, "voice.json"), []), record?.Description ?? "");
        Voice.ReportStage($"Imported {record?.DisplayName ?? id} from {path}.");
    }

    /// <summary>The OmniVoice custom voice area the save writes and the import restores under.</summary>
    private string VoiceAreaRoot => Path.Combine(Path.GetFullPath(_workflow.DataRoot), "voices", OmniVoice.OmniVoiceProvider.ProviderId);

    private void StartVoiceTranscription(string path)
    {
        _voiceTranscription = Voice.AcceptForReviewAsync(path);
    }

    /// <summary>
    /// The production transcription: one STT worker run inside its own kill-on-close job under
    /// the shared worker deadlines, reporting its words. The launch facts arrive from the
    /// composition root through the constructor. Cancellation abandons the run; every
    /// failure carries the worker's own message so the Voice line names the cause.
    /// </summary>
    private static async Task<IReadOnlyList<Stt.SttProtocol.SttWord>> RunVoiceTranscription(
        VoiceSttLaunch launch, string path, CancellationToken cancellation)
    {
        using var job = ProcessControl.JobObject.CreateKillOnClose();
        var client = new Stt.SttWorkerClient(job);
        string correlationId = Guid.NewGuid().ToString("D");
        var options = new Stt.SttWorkerRunOptions
        {
            PythonExecutable = launch.PythonExecutable,
            WorkerScript = launch.WorkerScript,
            WorkingDirectory = launch.WorkingDirectory,
            RequestLine = Stt.SttProtocol.TranscribeRequest(correlationId, path),
            CorrelationId = correlationId,
            HandshakeTimeout = WorkerClient.WorkerClientRun.DefaultHandshakeTimeout,
            TotalTimeout = WorkerClient.WorkerClientRun.DefaultTotalTimeout,
            ExitTimeout = WorkerClient.WorkerClientRun.DefaultExitTimeout,
            CancelGracePeriod = WorkerClient.WorkerClientRun.DefaultCancelGracePeriod,
        };
        Stt.SttWorkerOutcome outcome = await Task.Run(
            () => client.Run(options, cancellation), cancellation).ConfigureAwait(false);
        return outcome.Words;
    }
    /// <summary>
    /// The production save: one voice package under the OmniVoice provider's custom voice area,
    /// through the bundled FFmpeg pair resolved at save time, so a missing binary is a save-time
    /// in-window line and never a startup failure. The pool serves the native OmniVoice shape.
    /// </summary>
    private static Task<Voice.VoicePackageSaveResult> RunVoiceSave(
        VoiceSttLaunch launch, string dataRoot, VoiceSaveArguments arguments, CancellationToken cancellation)
    {
        Audio.FfmpegTools tools = Audio.FfmpegTools.Resolve(launch.AppRoot);
        string areaRoot = Path.Combine(Path.GetFullPath(dataRoot), "voices", OmniVoice.OmniVoiceProvider.ProviderId);
        var request = new Voice.VoicePackageRequest(
            arguments.SourcePath,
            arguments.KeptClips,
            arguments.Name,
            arguments.Gender,
            arguments.Accent,
            arguments.Note,
            OmniVoice.OmniVoiceProvider.ProviderId,
            areaRoot);
        return Task.Run(
            () => new Voice.BundledVoicePackageWriter(tools).Save(request, cancellation), cancellation);
    }
    /// <summary>
    /// Records the packaged note in the configuration under the saved package slug, so the
    /// picker row the merged catalog offers shows the note. A cleared note removes it, which
    /// matches the picker's note semantics of showing none.
    /// </summary>
    private void SeedSavedVoiceNote(Voice.VoicePackageSaveResult result, string note)
    {
        string slug = Path.GetFileName(result.PackageDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (slug.Length == 0)
            return;
        // Export moves the most recent package, so every save refreshes it here on the
        // composition-root context, the same place the note seed runs.
        _lastSavedVoicePackage = result.PackageDirectory;
        try
        {
            _document.SetNote(new Speech.VoiceReference(OmniVoice.OmniVoiceProvider.ProviderId, slug), note);
        }
        catch (BootstrapFailedException failure)
        {
            NoteFailure(AppScreen.Voice, failure.Message);
        }
    }

}
