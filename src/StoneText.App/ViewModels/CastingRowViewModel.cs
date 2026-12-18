using System.ComponentModel;
using System.Windows.Input;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// One voice row of the picker: the normalized catalog voice with its accent, availability with
/// a problem reason, the session's failed-preview mark, the provider's multilingual mark, the
/// user's ban and note, and the one mark the selected role gives it. Availability is a catalog
/// display fact about whether the voice still exists. Whether the voice may go to the active role
/// is not the row's decision: <see cref="Mark"/> and <see cref="RefusalReason"/> carry the shared
/// assignability answer, so a row cannot look assignable and then revert after the click. The row
/// carries no casting policy; it mirrors one cast snapshot and restates its mark when the selected
/// role changes. A ban and a note are configuration, not casting: they change what the row shows
/// and what the picker's name filter matches, and they never move an assignment.
/// </summary>
internal sealed class CastingRowViewModel(
    VoiceReference reference,
    string displayName,
    VoiceGender gender,
    VoiceAccent accent,
    string? accentCode,
    bool isAvailable,
    string? problemReason,
    bool isMultilingual,
    bool isBanned,
    string? note,
    Action toggleBan,
    Func<string, bool> saveNote,
    Action play,
    Func<bool> canPlay,
    Action select,
    Func<bool> canSelect) : INotifyPropertyChanged
{
    private VoiceMark _mark = VoiceMark.Eligible;
    private string? _accessibleName;
    private string? _refusalReason;
    private bool _isSelectable;
    private bool _isCurrentChoice;
    private bool _isPreparing;
    private bool _isPlaying;
    private string? _previewFailureReason;
    private bool _isBanned = isBanned;
    private string _noteText = note ?? "";
    private string _noteDraft = note ?? "";
    private bool _isEditingNote;
    private bool _committingNote;

    /// <summary>The provider-qualified identity; display names and labels are never identity.</summary>
    public VoiceReference Reference { get; } = reference;

    public string VoiceId => Reference.VoiceId;

    /// <summary>The voice's gender; the column it appears in is the one thing it decides.</summary>
    public VoiceGender Gender { get; } = gender;

    /// <summary>The normalized accent; the picker's accent selection reads this, never names or descriptions.</summary>
    public VoiceAccent Accent { get; } = accent;

    public string DisplayName { get; } = displayName;

    /// <summary>
    /// The raw two-letter code a custom voice's JSON carries (FR), or null for a normalized
    /// voice. Display only: the accent selection reads <see cref="Accent"/>, never this.
    /// </summary>
    public string? AccentCode { get; } = accentCode;

    /// <summary>
    /// The picker's accent line: a custom voice's raw code verbatim, otherwise the US, UK, or
    /// unknown label of the normalized accent. The name filter and the accessible name read
    /// this, so the raw code is searchable and spoken.
    /// </summary>
    public string AccentLabel => AccentLabelFor(Accent, AccentCode);

    /// <summary>
    /// The accent line both the row and the picker's pre-filter read, so a custom voice's raw code
    /// and the fallback labels stay the same before and after the row exists.
    /// </summary>
    internal static string AccentLabelFor(VoiceAccent accent, string? accentCode) =>
        accentCode is { Length: > 0 }
            ? $"{accentCode} accent"
            : accent switch
            {
                VoiceAccent.Us => "US accent",
                VoiceAccent.Uk => "UK accent",
                _ => "unknown accent",
            };

    /// <summary>
    /// The provider's multilingual mark. Automatic casting never chooses the voice, while a manual
    /// choice still may, so the mark is a display fact and never a refusal.
    /// </summary>
    public bool IsMultilingual { get; } = isMultilingual;

    /// <summary>
    /// True while the user bans this voice from automatic casting. The voice stays offered and
    /// stays hand-assignable; only the next automatic casting pass skips it.
    /// </summary>
    public bool IsBanned => _isBanned;

    /// <summary>The muted exclusion tag beside the accent: the ban, the multilingual mark, or both.</summary>
    public string ExclusionTag => (_isBanned, IsMultilingual) switch
    {
        (true, true) => "banned · multilingual",
        (true, false) => "banned",
        (false, true) => "multilingual",
        _ => "",
    };

    public bool HasExclusionTag => ExclusionTag.Length > 0;

    /// <summary>The note's one line under the row, empty when the voice has none.</summary>
    public string NoteText => _noteText;

    public bool HasNote => _noteText.Length > 0;

    /// <summary>The inline editor's text while it is open.</summary>
    public string NoteDraft
    {
        get => _noteDraft;
        set
        {
            string text = value ?? "";
            if (_noteDraft == text) return;
            _noteDraft = text;
            RaiseChanged(nameof(NoteDraft));
        }
    }

    /// <summary>True while the one inline note editor is open under this row.</summary>
    public bool IsEditingNote
    {
        get => _isEditingNote;
        private set
        {
            if (_isEditingNote == value) return;
            _isEditingNote = value;
            RaiseChanged(nameof(IsEditingNote));
        }
    }

    /// <summary>The compact Ban control's glyph: a ban mark, or the release mark once banned.</summary>
    public string BanGlyph => _isBanned ? "\u21BA" : "\u2298";

    /// <summary>The Ban control's spoken name, which states the action and the voice it acts on.</summary>
    public string BanAccessibleName => _isBanned
        ? $"Allow {DisplayName} for automatic casting"
        : $"Ban {DisplayName} from automatic casting";

    /// <summary>The Ban control's hold instruction, stated once as its tooltip and help text.</summary>
    public string BanHelpText => _isBanned
        ? "Hold for one second to allow this voice in automatic casting."
        : "Hold for one second to ban this voice from automatic casting.";

    /// <summary>The note control's label and spoken name, which follows whether a note exists.</summary>
    public string NoteActionText => HasNote ? "Edit note" : "Add note";

    /// <summary>Stable per-row UIA identity, so automation and assistive tools address one row exactly.</summary>
    public string RowAutomationId => $"CastingRow:{VoiceId}";

    public bool IsAvailable { get; } = isAvailable;

    public string ProblemText => problemReason ?? "";

    /// <summary>
    /// The selected role's one mark for this voice. The row holds no casting policy: the mark is
    /// the shared answer's kind, the holder it names, and the reason the tooltip and the spoken
    /// name carry.
    /// </summary>
    public VoiceMark Mark => _mark;

    public VoiceMarkKind MarkKind => _mark.Kind;

    /// <summary>True when a fallback row holds the voice, so the name reads struck and the take is refused.</summary>
    public bool IsReserved => _mark.Kind == VoiceMarkKind.Reserved;

    /// <summary>True when the voice lies outside the active fallback row's gender rule.</summary>
    public bool IsOutOfScope => _mark.Kind == VoiceMarkKind.OutOfScope;

    /// <summary>True when the name reads struck because the voice cannot be picked.</summary>
    public bool IsStruck => _mark.IsStruck;

    /// <summary>True when the row reads on disabled ink because it is not this role's business.</summary>
    public bool IsDimmed => _mark.IsDimmed;

    /// <summary>The one middle-slot mark, "in use" or "in use · holder", or empty when there is none.</summary>
    public string MarkText => _mark.Text;

    public bool HasMark => MarkText.Length > 0;

    /// <summary>The display name of the holder a held or reserved voice names, or empty.</summary>
    public string HolderText => _mark.Holder ?? "";

    /// <summary>The mark's user-visible reason, or null when the mark carries none.</summary>
    public string? MarkReason => _mark.Reason;

    /// <summary>Restates the row's one mark; a role change reaches the fixed row through this.</summary>
    public void SetMark(VoiceMark mark)
    {
        if (_mark == mark) return;
        _mark = mark;
        RaiseChanged(nameof(Mark));
        RaiseChanged(nameof(MarkKind));
        RaiseChanged(nameof(IsReserved));
        RaiseChanged(nameof(IsOutOfScope));
        RaiseChanged(nameof(IsStruck));
        RaiseChanged(nameof(IsDimmed));
        RaiseChanged(nameof(MarkText));
        RaiseChanged(nameof(HasMark));
        RaiseChanged(nameof(HolderText));
        RaiseChanged(nameof(MarkReason));
        RaiseChanged(nameof(ToolTipText));
        RaiseChanged(nameof(DetailText));
        RefreshAccessibleName();
    }

    /// <summary>
    /// Restates the row's ban after the document wrote it. The row's own command only calls this
    /// through the screen, so a refused write leaves the row on its previous state.
    /// </summary>
    public void SetBanned(bool banned)
    {
        if (_isBanned == banned) return;
        _isBanned = banned;
        RaiseChanged(nameof(IsBanned));
        RaiseChanged(nameof(ExclusionTag));
        RaiseChanged(nameof(HasExclusionTag));
        RaiseChanged(nameof(BanGlyph));
        RaiseChanged(nameof(BanAccessibleName));
        RaiseChanged(nameof(BanHelpText));
        RefreshAccessibleName();
    }

    /// <summary>
    /// Restates the row's note after the document wrote it, and its exclusion tag when the record
    /// now exists or was removed.
    /// </summary>
    public void SetNote(string? note)
    {
        string text = note ?? "";
        if (_noteText == text) return;
        _noteText = text;
        RaiseChanged(nameof(NoteText));
        RaiseChanged(nameof(HasNote));
        RaiseChanged(nameof(NoteActionText));
        RefreshAccessibleName();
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
        RaiseChanged(nameof(ToolTipText));
        RaiseChanged(nameof(DetailText));
        RefreshAccessibleName();
    }

    /// <summary>
    /// The row's tooltip: the mark's reason, otherwise the catalog's own problem, then a failed
    /// preview, or null when the accent alone is all the row has to say. The full refusal reason
    /// lives here once per row instead of being repeated as every row's visible text.
    /// </summary>
    public string? ToolTipText
    {
        get
        {
            List<string> parts = [];
            if (MarkReason is { Length: > 0 } reason)
                parts.Add(reason);
            else if (ProblemText.Length > 0)
                parts.Add(ProblemText);
            if (PreviewFailureText.Length > 0)
                parts.Add(PreviewFailureText);
            return parts.Count == 0 ? null : string.Join(" — ", parts);
        }
    }

    /// <summary>The row's help text: the accent followed by everything <see cref="ToolTipText"/> says.</summary>
    public string DetailText =>
        ToolTipText is { } detail ? $"{AccentLabel} — {detail}" : AccentLabel;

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
    /// The row's one spoken name: the voice and its accent, who holds it, whether it is the
    /// active role's choice, why it cannot be taken, its exclusion state, and its note. Assistive
    /// technology reads the state that the strike-through, the tag, and the note line only draw.
    /// </summary>
    public string AccessibleName => _accessibleName ??= BuildAccessibleName();

    private string BuildAccessibleName()
    {
        List<string> parts = [DisplayName, AccentLabel];
        if (IsBanned)
            parts.Add("banned from automatic casting");
        if (IsMultilingual)
            parts.Add("multilingual");
        if (MarkKind == VoiceMarkKind.Held && HolderText.Length > 0)
            parts.Add($"held by {HolderText}");
        if (IsCurrentChoice)
            parts.Add("current choice");
        if (MarkReason is { Length: > 0 } reason)
            parts.Add(reason);
        if (ProblemText.Length > 0 && ProblemText != MarkReason)
            parts.Add(ProblemText);
        if (PreviewFailureText.Length > 0)
            parts.Add(PreviewFailureText);
        if (HasNote)
            parts.Add($"note: {NoteText}");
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

    public ICommand PlayCommand { get; } = new RelayCommand(() => play(), canPlay);

    /// <summary>Takes this voice for the assignment target, which moves it from any ordinary holder.</summary>
    public ICommand SelectCommand { get; } = new RelayCommand(() => select(), canSelect);

    /// <summary>Toggles the ban through the document; the screen reports a refused write.</summary>
    public ICommand BanCommand { get; } = new RelayCommand(() => toggleBan());

    /// <summary>Opens the one inline note editor seeded with the saved note.</summary>
    public ICommand BeginNoteCommand => _beginNote ??= new RelayCommand(BeginNote);

    /// <summary>Saves the editor's trimmed text; an empty text clears the note.</summary>
    public ICommand CommitNoteCommand => _commitNote ??= new RelayCommand(CommitNote);

    /// <summary>Closes the editor and drops the draft.</summary>
    public ICommand CancelNoteCommand => _cancelNote ??= new RelayCommand(CancelNote);

    private ICommand? _beginNote;
    private ICommand? _commitNote;
    private ICommand? _cancelNote;

    private void BeginNote()
    {
        NoteDraft = _noteText;
        IsEditingNote = true;
    }

    private void CommitNote()
    {
        if (_committingNote || !IsEditingNote)
            return;
        _committingNote = true;
        try
        {
            string draft = NoteDraft.Trim();
            if (!saveNote(draft))
                return;
            SetNote(draft);
            NoteDraft = draft;
            IsEditingNote = false;
        }
        finally
        {
            _committingNote = false;
        }
    }

    private void CancelNote()
    {
        NoteDraft = _noteText;
        IsEditingNote = false;
    }

    private void RaiseChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public event PropertyChangedEventHandler? PropertyChanged;
}
