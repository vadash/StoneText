using System.Windows.Input;

namespace StoneText.App.ViewModels;

/// <summary>
/// One chronological Voice review row: the clip index, its audio window, and its editable
/// transcript. Keep and golden changes rebuild the row list, so this row is a snapshot the
/// list template binds; edits commit through the Voice command, never through this row.
/// </summary>
internal sealed class VoiceClipRowViewModel(VoiceClipRow row)
{
    /// <summary>The clip order, starting at zero.</summary>
    public int Index => row.Index;

    /// <summary>The clip start in seconds.</summary>
    public double Start => row.Start;

    /// <summary>The start as m:ss for the row label.</summary>
    public string StartLabel => $"{(int)(Start / 60)}:{(int)(Start % 60):D2}";

    /// <summary>The clip duration in seconds.</summary>
    public double Duration => row.Duration;

    /// <summary>The duration as a whole-second label.</summary>
    public string DurationLabel => $"{Duration:0}s";

    /// <summary>The verbatim transcript; the TextBox commits edits through the Voice command.</summary>
    public string Transcript => row.Transcript;

    /// <summary>Whether the row is kept.</summary>
    public bool IsKept => row.IsKept;

    /// <summary>Whether the row holds the one golden star.</summary>
    public bool IsGolden => row.IsGolden;
}
