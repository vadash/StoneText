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

    // The voices the last sync observed. A sync announces only a transition into one of them, so
    // the repeated state notifications of one preview stay silent.
    private VoiceReference? _lastPreparing;
    private VoiceReference? _lastPlaying;

    // The session's failed previews, keyed by voice, so a rebuild keeps the mark on the row.
    private readonly Dictionary<VoiceReference, string> _previewFailures = new();

    /// <summary>
    /// The screen's one live-region sentence: what the window's single live element speaks. It is
    /// empty until the screen announces something, and each announcement publishes the sentence
    /// again even when the text did not change, so the window's live-region event is what the user
    /// hears, not the difference between two sentences.
    /// </summary>
    public string LiveAnnouncementText { get; private set; } = "";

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
        // Both voices are read once, so the rows and the announcement describe the same state
        // even while the audition's background synthesis moves it.
        VoiceReference? preparing = _audition.Preparing;
        VoiceReference? playing = _audition.Playing;
        VoiceReference? previousPreparing = _lastPreparing;
        VoiceReference? previousPlaying = _lastPlaying;
        _lastPreparing = preparing;
        _lastPlaying = playing;
        foreach (CastingRowViewModel row in Rows)
        {
            row.IsPreparing = preparing == row.Reference;
            row.IsPlaying = playing == row.Reference;
        }
        // Reaching Playing is a successful preview, so that voice's failed mark is spent.
        if (playing is not null)
            ClearVoiceFailure(playing);
        CommandManager.InvalidateRequerySuggested();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreparingVoice)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayingVoice)));
        // Preparing is checked first so the synthesis start is spoken before the ready line. A miss
        // clears Preparing and sets Playing in one state change, so that change announces ready
        // alone; a stop moves both to null and announces nothing, because no state is left to speak.
        if (preparing is not null && preparing != previousPreparing)
            Announce($"Preparing voice {preparing.VoiceId}.");
        else if (playing is not null && playing != previousPlaying)
            Announce($"Voice ready: {playing.VoiceId}.");
    }

    /// <summary>
    /// Marks a failed synthesis of one voice's fixed sentence for the session: the map keeps the
    /// reason for rows a rebuild creates, and every row already on screen carries it now. The mark
    /// is display state only, so selectability and availability never change.
    /// </summary>
    private void MarkVoiceFailed(VoiceReference voice, string reason)
    {
        if (string.IsNullOrEmpty(reason))
            return;
        _previewFailures[voice] = reason;
        foreach (CastingRowViewModel row in Rows)
        {
            if (row.Reference == voice)
                row.MarkPreviewFailed(reason);
        }
    }

    /// <summary>Clears one voice's failed mark after its next successful preview.</summary>
    private void ClearVoiceFailure(VoiceReference voice)
    {
        if (!_previewFailures.Remove(voice))
            return;
        foreach (CastingRowViewModel row in Rows)
        {
            if (row.Reference == voice)
                row.ClearPreviewFailure();
        }
    }

    /// <summary>
    /// Publishes one live-region sentence through <see cref="LiveAnnouncementText"/>, so the window
    /// raises one live-region event per real state transition. An empty message has nothing to say
    /// and raises nothing. A message equal to the current one is still published, because the event
    /// is what the user hears and a repeated voice can be a new event. The no-duplicate rule lives
    /// in the callers: the readiness equality gate and the remembered preparing and playing voices
    /// announce only a transition.
    /// </summary>
    private void Announce(string message)
    {
        if (message.Length == 0)
            return;
        LiveAnnouncementText = message;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LiveAnnouncementText)));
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
    /// Plays the fixed sentence through the chain policy with the gap forced to zero, over the
    /// screen's one audition. The Settings screen borrows this so two auditions never share the
    /// player; the first offered row voices it, and an empty offer plays nothing.
    /// </summary>
    public Task PreviewProcessedAsync(Conversion.OutputPolicy policy, Func<string, string, string> process)
    {
        CastingRowViewModel? row = Rows.FirstOrDefault();
        if (row is null)
            return Task.CompletedTask;
        CastingFailureText = "";
        return _audition.PlayProcessedAsync(row.Reference, policy, process, CancellationToken.None);
    }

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
