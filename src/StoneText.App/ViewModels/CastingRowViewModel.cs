using System.ComponentModel;
using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>
/// One voice row of the picker: the normalized catalog voice with its accent, availability with
/// a problem reason, the session's failed-preview mark, and the strike state the view reads.
/// Availability is a catalog display fact about whether the voice still exists. Whether the voice
/// may go to the active role is not the row's decision: <see cref="RefusalReason"/> carries the
/// shared assignability answer, so a row cannot look assignable and then revert after the click.
/// The row carries no casting policy; it mirrors one cast snapshot.
/// </summary>
internal sealed class CastingRowViewModel(
    VoiceReference reference,
    string displayName,
    VoiceGender gender,
    VoiceAccent accent,
    bool isAvailable,
    string? problemReason,
    Action play,
    Func<bool> canPlay,
    Action select,
    Func<bool> canSelect) : INotifyPropertyChanged
{
    private bool _isHeldByOther;
    private string _heldByText = "";
    private string? _accessibleName;
    private string? _refusalReason;
    private bool _isSelectable;
    private bool _isCurrentChoice;
    private bool _isPreparing;
    private bool _isPlaying;
    private string _filterNoteText = "";
    private string? _previewFailureReason;

    /// <summary>The provider-qualified identity; display names and labels are never identity.</summary>
    public VoiceReference Reference { get; } = reference;

    public string VoiceId => Reference.VoiceId;

    /// <summary>The voice's gender; the column it appears in is the one thing it decides.</summary>
    public VoiceGender Gender { get; } = gender;

    /// <summary>The normalized accent; the picker's accent selection reads this, never names or descriptions.</summary>
    public VoiceAccent Accent { get; } = accent;

    public string DisplayName { get; } = displayName;

    public string AccentLabel => Accent switch
    {
        VoiceAccent.Us => "US accent",
        VoiceAccent.Uk => "UK accent",
        _ => "unknown accent",
    };

    /// <summary>Stable per-row UIA identity, so automation and assistive tools address one row exactly.</summary>
    public string RowAutomationId => $"CastingRow:{VoiceId}";

    public bool IsAvailable { get; } = isAvailable;

    public string ProblemText => problemReason ?? "";

    /// <summary>
    /// The user-visible reason the name filter kept this row although its name does not match, or
    /// empty when the row matches or the filter is clear. A kept held voice names its holder, so
    /// the row explains why it stays in a filtered column.
    /// </summary>
    public string FilterNoteText
    {
        get => _filterNoteText;
        set
        {
            if (_filterNoteText == value) return;
            _filterNoteText = value;
            RaiseChanged(nameof(FilterNoteText));
            RaiseChanged(nameof(DetailText));
        }
    }

    /// <summary>
    /// True when this voice's last preview synthesis failed during the session. The failure marks
    /// the row only: it never changes availability, selectability, or what the cast may take.
    /// </summary>
    public bool HasPreviewFailure => _previewFailureReason is not null;

    /// <summary>The failed preview's second line, "Preview failed: &lt;reason&gt;", or empty when none failed.</summary>
    public string PreviewFailureText =>
        _previewFailureReason is { } reason ? $"Preview failed: {reason}" : "";

    /// <summary>
    /// Marks one failed synthesis of this voice's fixed sentence for the session. The row stays
    /// listed and selectable; its next successful preview clears the mark.
    /// </summary>
    public void MarkPreviewFailed(string reason)
    {
        if (_previewFailureReason == reason) return;
        _previewFailureReason = reason;
        RaisePreviewFailureChanged();
    }

    /// <summary>Clears the failed-preview mark after this voice's next successful preview.</summary>
    public void ClearPreviewFailure()
    {
        if (_previewFailureReason is null) return;
        _previewFailureReason = null;
        RaisePreviewFailureChanged();
    }

    private void RaisePreviewFailureChanged()
    {
        RaiseChanged(nameof(HasPreviewFailure));
        RaiseChanged(nameof(PreviewFailureText));
        RaiseChanged(nameof(DetailText));
        RefreshAccessibleName();
    }

    /// <summary>
    /// The row's second line: the accent, then the reason it cannot be used when one exists,
    /// otherwise a failed preview, then the reason the name filter kept it. Two lines carry the
    /// audible facts the name alone never shows.
    /// </summary>
    public string DetailText => ProblemText.Length > 0
        ? $"{AccentLabel} — {ProblemText}"
        : PreviewFailureText.Length > 0
            ? $"{AccentLabel} — {PreviewFailureText}"
            : FilterNoteText.Length > 0
                ? $"{AccentLabel} — {FilterNoteText}"
                : AccentLabel;

    /// <summary>
    /// Whether the assignment target may take this voice: the catalog still carries it, the
    /// shared assignability answer has no refusal for it, and an active role exists to take it. A
    /// voice an ordinary role holds stays selectable, because selecting it takes the voice from
    /// that role. The screen owns the value, because audition rows without a role are never
    /// selectable.
    /// </summary>
    public bool IsSelectable
    {
        get => _isSelectable;
        set
        {
            if (_isSelectable == value) return;
            _isSelectable = value;
            RaiseChanged(nameof(IsSelectable));
        }
    }

    /// <summary>
    /// True when any other role holds this voice, whatever the provenance of that hold; the row
    /// reads crossed out and selecting it moves the voice.
    /// </summary>
    public bool IsHeldByOther
    {
        get => _isHeldByOther;
        set
        {
            if (_isHeldByOther == value) return;
            _isHeldByOther = value;
            RaiseChanged(nameof(IsHeldByOther));
            RefreshAccessibleName();
        }
    }

    /// <summary>
    /// The display name of the other role that holds this voice, or empty when no other role
    /// holds it. The screen sets it with <see cref="IsHeldByOther"/>, so a spoken row names the
    /// holder that the strike-through only draws.
    /// </summary>
    public string HeldByText
    {
        get => _heldByText;
        set
        {
            if (_heldByText == value) return;
            _heldByText = value;
            RaiseChanged(nameof(HeldByText));
            RefreshAccessibleName();
        }
    }

    /// <summary>
    /// The row's one spoken name: the voice and its accent, who holds it, whether it is the
    /// active role's choice, and why it cannot be taken. Assistive technology reads the state
    /// that the strike-through and the bold choice mark only draw.
    /// </summary>
    public string AccessibleName => _accessibleName ??= BuildAccessibleName();

    private string BuildAccessibleName()
    {
        List<string> parts = [DisplayName, AccentLabel];
        if (_heldByText.Length > 0)
            parts.Add($"held by {_heldByText}");
        if (IsCurrentChoice)
            parts.Add("current choice");
        if (RefusalReason is { Length: > 0 } refusal)
            parts.Add(refusal);
        if (ProblemText.Length > 0)
            parts.Add(ProblemText);
        if (PreviewFailureText.Length > 0)
            parts.Add(PreviewFailureText);
        return string.Join(", ", parts);
    }

    private void RefreshAccessibleName()
    {
        string name = BuildAccessibleName();
        if (_accessibleName == name)
            return;
        _accessibleName = name;
        RaiseChanged(nameof(AccessibleName));
    }

    /// <summary>
    /// The one line's trailing text: the accent, or the shared answer's refusal reason when there
    /// is one. The reason replaces the accent instead of following it, so a refused row states why
    /// in words and no state is carried by colour alone.
    /// </summary>
    public string TrailingText => RefusalReason is { Length: > 0 } refusal ? refusal : AccentLabel;

    /// <summary>
    /// The shared assignability answer's user-visible reason this voice may not go to the active
    /// role, or null when it may. The row holds no policy of its own: the value is the same answer
    /// the assignment guard throws. A null reason alone does not make the row selectable, because
    /// selectability also needs an available catalog row and an active role.
    /// </summary>
    public string? RefusalReason
    {
        get => _refusalReason;
        set
        {
            if (_refusalReason == value) return;
            _refusalReason = value;
            RaiseChanged(nameof(RefusalReason));
            RaiseChanged(nameof(TrailingText));
            RefreshAccessibleName();
        }
    }

    /// <summary>True when the assignment target's current voice assignment is this voice.</summary>
    public bool IsCurrentChoice
    {
        get => _isCurrentChoice;
        set
        {
            if (_isCurrentChoice == value) return;
            _isCurrentChoice = value;
            RaiseChanged(nameof(IsCurrentChoice));
            RefreshAccessibleName();
        }
    }

    /// <summary>
    /// True while this voice's preview is being synthesized, so the row shows Preparing and its
    /// play control is disabled until the recording lands or the preview is stopped.
    /// </summary>
    public bool IsPreparing
    {
        get => _isPreparing;
        set
        {
            if (_isPreparing == value) return;
            _isPreparing = value;
            RaiseChanged(nameof(IsPreparing));
            RaiseChanged(nameof(PlayLabel));
            RaiseChanged(nameof(PlayAccessibleName));
        }
    }

    /// <summary>True while this voice's cached recording is playing, so the row's play control offers Stop.</summary>
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            RaiseChanged(nameof(IsPlaying));
            RaiseChanged(nameof(PlayLabel));
            RaiseChanged(nameof(PlayAccessibleName));
        }
    }

    /// <summary>
    /// The play control's label: "Stop" while this voice plays, "Preparing" while its recording is
    /// being synthesized, and "Play" otherwise.
    /// </summary>
    public string PlayLabel => IsPlaying ? "Stop" : IsPreparing ? "Preparing" : "Play";

    /// <summary>The play control's spoken name: its current label with the voice it acts on.</summary>
    public string PlayAccessibleName => $"{PlayLabel} {DisplayName}";

    public System.Windows.Input.ICommand PlayCommand { get; } = new RelayCommand(() => play(), canPlay);

    /// <summary>Takes this voice for the assignment target, which moves it from any ordinary holder.</summary>
    public System.Windows.Input.ICommand SelectCommand { get; } = new RelayCommand(() => select(), canSelect);

    /// <summary>
    /// The row surface's select control. Unlike <see cref="SelectCommand"/> it stays executable
    /// when the shared answer refuses the take, because the surface wraps the row's Play control
    /// and a disabled surface would disable Play with it; a refused press reports the reason
    /// through the same take path. Keyboard takes keep using the gated select command.
    /// </summary>
    public System.Windows.Input.ICommand RowSelectCommand { get; } = new RelayCommand(() => select());

    private void RaiseChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public event PropertyChangedEventHandler? PropertyChanged;
}
