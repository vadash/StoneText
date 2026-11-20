using System.Windows.Input;

namespace StoneText.App.ViewModels;

/// <summary>
/// Voice ingress, review, and file exchange: the drop gate the existing drop funnel reaches while
/// the Voice screen is active, the browse command the view injects its audio picker into, and the
/// export/import pair the view injects its voice file pickers into. Accepting one or more
/// allow-listed files in drop order starts the merged transcription; the grouped review rows
/// publish when it lands. Export moves the most recently saved package as one .stonevoice file;
/// import restores one back under the custom voice area as a working voice. The lifecycle steps
/// themselves live in the voice lifecycle module; this slice keeps only the gate, the pickers,
/// and the commands.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private Task _voiceTranscription = Task.CompletedTask;

    /// <summary>
    /// The voice lifecycle the drop gate, pickers, and commands delegate to: it computes the
    /// custom voice area, runs the production transcription and save, moves voice files through
    /// the exchange, and tracks the most recently saved package with its note seed.
    /// </summary>
    private readonly Voice.VoiceLifecycle _voiceLifecycle;

    /// <summary>Set by the view; returns the picked chapter audio path or null when cancelled.</summary>
    public Func<string?>? PickVoiceAudioPath { get; set; }

    /// <summary>Browses for one chapter audio file; enabled once the view injects its picker.</summary>
    public ICommand VoiceAudioCommand { get; }

    /// <summary>Set by the view; returns the picked voice export path or null when cancelled.</summary>
    public Func<string?>? PickVoiceExportPath { get; set; }

    /// <summary>Set by the view; returns the picked voice import paths, or null or empty when cancelled.</summary>
    public Func<IReadOnlyList<string>?>? PickVoiceImportPath { get; set; }

    /// <summary>Exports the most recently saved voice package; enabled once a save lands and the view injects its picker.</summary>
    public ICommand VoiceExportCommand { get; }

    /// <summary>Imports voice files as working voices; enabled once the view injects its picker.</summary>
    public ICommand VoiceImportCommand { get; }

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
        if (_voiceLifecycle.LastSavedVoicePackage is not { } package)
            return;
        try
        {
            StoneText.App.Voice.VoiceLifecycle.ExportPackage(package, path);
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
    /// The voice import entry. A null picker or a null or empty pick is a cancelled picker and
    /// changes nothing, exactly like the audio entry. Each picked file restores under the
    /// OmniVoice custom voice area, so the merged catalog offers it as a working voice; its
    /// packaged note seeds the configuration through the save path. One success reports the
    /// legacy single line; several successes report the count with their display names, and any
    /// failures then refuse the Voice line with each picked path first while the stage stands.
    /// </summary>
    internal void ImportVoice()
    {
        if (PickVoiceImportPath is not { } pick)
            return;
        if (pick() is not { } paths || paths.Count == 0)
            return;
        var displayNames = new List<string>(paths.Count);
        var failureMessages = new List<string>();
        foreach (string path in paths)
        {
            string restored;
            try
            {
                restored = _voiceLifecycle.ImportPackage(path);
            }
            catch (Voice.VoicePackageSaveException failure)
            {
                failureMessages.Add(failure.Message);
                continue;
            }
            catch (Exception failure)
            {
                failureMessages.Add(failure.Message);
                continue;
            }
            string id = Path.GetFileName(restored.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var record = _voiceLifecycle.FindImportedRecord(id);
            _voiceLifecycle.SeedSavedVoiceNote(new Voice.VoicePackageSaveResult(restored, Path.Combine(restored, "voice.json"), []), record?.Description ?? "");
            displayNames.Add(record?.DisplayName ?? id);
        }
        if (displayNames.Count == 0)
        {
            if (failureMessages.Count > 0)
                Voice.Refuse(string.Join("; ", failureMessages));
            return;
        }
        if (displayNames.Count == 1 && failureMessages.Count == 0)
        {
            Voice.ReportStage($"Imported {displayNames[0]} from {paths[0]}.");
            return;
        }
        Voice.ReportStage($"Imported {displayNames.Count} voices: {string.Join(", ", displayNames)}.");
        if (failureMessages.Count > 0)
            Voice.Refuse(string.Join("; ", failureMessages));
    }

    private void StartVoiceTranscription(IReadOnlyList<string> paths)
    {
        _voiceTranscription = Voice.AcceptForReviewAsync(paths);
    }
}
