using System.Windows.Input;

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
    /// Overrides the transcription the Voice screen runs, so tests script words without a worker
    /// process. The production transcription stays the constructor default.
    /// </summary>
    internal Func<string, CancellationToken, Task<IReadOnlyList<Stt.SttProtocol.SttWord>>> ClipTranscriber
    {
        set => Voice.Transcribe = value;
    }

    /// <summary>
    /// Overrides the word slicer the Voice screen runs, so tests stage fixed clips.
    /// </summary>
    internal Func<IReadOnlyList<Stt.SttProtocol.SttWord>, IReadOnlyList<Voice.ReferenceClip>> ClipSlicerHook
    {
        set => Voice.Slice = value;
    }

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
    /// the shared worker deadlines, reporting its words. Cancellation abandons the run; every
    /// failure carries the worker's own message so the Voice line names the cause.
    /// </summary>
    private static async Task<IReadOnlyList<Stt.SttProtocol.SttWord>> RunVoiceTranscription(
        string path, CancellationToken cancellation)
    {
        using var job = ProcessControl.JobObject.CreateKillOnClose();
        var client = new Stt.SttWorkerClient(job);
        string correlationId = Guid.NewGuid().ToString("D");
        var options = new Stt.SttWorkerRunOptions
        {
            PythonExecutable = VoiceSttLaunch.PythonExecutable,
            WorkerScript = VoiceSttLaunch.WorkerScript,
            WorkingDirectory = VoiceSttLaunch.WorkingDirectory,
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
}
