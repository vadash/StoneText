using System.Windows.Input;
using StoneText.App.Bootstrap;

namespace StoneText.App.ViewModels;

/// <summary>
/// Voice ingress and review: the drop gate the existing drop funnel reaches while the Voice
/// screen is active, plus the browse command the view injects its audio picker into. Accepting
/// one allow-listed file holds its path and starts its transcription; the review rows publish
/// when it lands.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private Task _voiceTranscription = Task.CompletedTask;

    /// <summary>Set by the view; returns the picked chapter audio path or null when cancelled.</summary>
    public Func<string?>? PickVoiceAudioPath { get; set; }

    /// <summary>Browses for one chapter audio file; enabled once the view injects its picker.</summary>
    public ICommand VoiceAudioCommand { get; }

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
    /// Records the save-time note in the configuration under the saved package slug, so the
    /// picker row the merged catalog offers shows the note. An empty note seeds nothing, which
    /// matches the picker's note semantics of showing none.
    /// </summary>
    private void SeedSavedVoiceNote(Voice.VoicePackageSaveResult result)
    {
        string slug = Path.GetFileName(result.PackageDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string note = Voice.VoiceNote.Trim();
        if (slug.Length == 0 || note.Length == 0)
            return;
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
