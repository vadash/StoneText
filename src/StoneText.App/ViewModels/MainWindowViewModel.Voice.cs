using System.Windows.Input;

namespace StoneText.App.ViewModels;

/// <summary>
/// Voice ingress and review: the drop gate the existing drop funnel reaches while the Voice
/// screen is active, and the browse command the view injects its audio picker into. Accepting
/// one or more allow-listed files in drop order starts the merged transcription; the grouped
/// review rows publish when it lands. The lifecycle steps live in the voice lifecycle module;
/// this slice keeps only the gate, the picker, and the command.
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
    /// The Voice drop gate: one or more allow-listed chapter audio files are held in drop
    /// order, and every other payload is refused on the Voice line with the allow-list named.
    /// The live book never moves.
    /// </summary>
    private void DropVoice(IReadOnlyList<string> paths)
    {
        if (VoiceViewModel.RefusalFor(paths) is { } refusal)
        {
            Voice.Refuse(refusal);
            return;
        }
        StartVoiceTranscription(paths);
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
        StartVoiceTranscription([path]);
    }

    private void StartVoiceTranscription(IReadOnlyList<string> paths)
    {
        _voiceTranscription = Voice.AcceptForReviewAsync(paths);
    }
}
