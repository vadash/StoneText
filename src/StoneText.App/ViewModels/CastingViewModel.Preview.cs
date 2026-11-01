using System.ComponentModel;
using System.Windows.Input;
using StoneText.App.Conversion;
using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>The screen's view of the one preview audition: the Preparing and playing voices, and
/// the catalog revisions a preview's cache key records.</summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    // The catalog revision each provider's last successful read reported, keyed by provider id.
    // It is the package half of a preview's cache key, so a catalog change makes a new recording
    // rather than replaying one the provider's current catalog no longer describes.
    private readonly Dictionary<string, string> _catalogRevisions = new(StringComparer.Ordinal);

    /// <summary>The voice whose preview is being synthesized, shown as Preparing; null when none is.</summary>
    public VoiceReference? PreparingVoice => _audition.Preparing;

    /// <summary>The voice whose preview is playing, so its row offers Stop; null when nothing plays.</summary>
    public VoiceReference? PlayingVoice => _audition.Playing;

    /// <summary>
    /// The catalog revision a preview's cache key records for this provider. A provider whose
    /// revision is not known captures the unpublished sentinel, exactly as a synthesis identity
    /// does, instead of borrowing another provider's revision.
    /// </summary>
    private string ProviderRevision(string providerId) =>
        _catalogRevisions.TryGetValue(providerId, out string? revision)
            ? revision
            : SynthesisIdentity.UnpublishedRevision;

    /// <summary>
    /// Mirrors the audition's one-at-a-time state onto the picker rows and republishes the two
    /// voices, so Preparing disables the row's play control and the playing row can offer Stop.
    /// Raised on the marshal context, which is where the rows belong.
    /// </summary>
    private void SyncPreviewState()
    {
        foreach (CastingRowViewModel row in Rows)
        {
            row.IsPreparing = _audition.IsPreparing(row.Reference);
            row.IsPlaying = _audition.Playing == row.Reference;
        }
        CommandManager.InvalidateRequerySuggested();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreparingVoice)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayingVoice)));
    }

    /// <summary>
    /// The row's one play control: a press on the voice that is already playing stops it, and any
    /// other press plays that voice, recording it first on a miss. One player is all the screen
    /// has, so Play and Stop are the same action.
    /// </summary>
    public Task TogglePreviewAsync(CastingRowViewModel row)
    {
        if (_audition.Playing == row.Reference)
        {
            StopPreview();
            return Task.CompletedTask;
        }
        return PreviewAsync(row);
    }

    /// <summary>Leaving Casting stops the one player, so no preview plays under another screen.</summary>
    public void NotifyCastingClosed() => StopPreview();

    /// <summary>
    /// After a voice lands on the active role the user has finished auditioning: a pending
    /// synthesis is cancelled, and playback stops when it is a different voice. A press on the
    /// voice already playing then assigns it without interrupting the sound.
    /// </summary>
    private void StopAuditionAfterAssignment(VoiceReference voice)
    {
        if (_audition.Preparing is not null || (_audition.Playing is { } playing && playing != voice))
            StopPreview();
    }
}
