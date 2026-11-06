using System.Windows.Input;

namespace StoneText.App.ViewModels;

/// <summary>
/// Voice ingress: the drop gate the existing drop funnel reaches while the Voice screen is
/// active, plus the browse command the view injects its audio picker into. Accept means hold
/// the voice source path; transcription and slicing are later tickets.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>Set by the view; returns the picked chapter audio path or null when cancelled.</summary>
    public Func<string?>? PickVoiceAudioPath { get; set; }

    /// <summary>Browses for one chapter audio file; enabled once the view injects its picker.</summary>
    public ICommand VoiceAudioCommand { get; }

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
        Voice.Accept(paths[0]);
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
        Voice.Accept(path);
    }
}
