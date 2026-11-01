using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// One speaking role on the casting screen: the narrator, the two fallback reservations, and the
/// unknown speaker first, then the ranked characters with their dialogue-passage counts. The row
/// mirrors the workflow's state — its current manual voice assignment and its readiness problem —
/// and holds no casting policy of its own. Every row carries the same assign action, which
/// retargets the four-column picker to this role. Character rows also carry the casting preference
/// editor, which commits through the workflow and never rewrites assignments. Rows are rebuilt when
/// the workflow's role list changes; assignment and problem updates arrive through
/// <see cref="Sync"/> so an assignment never rebuilds the collections a view is iterating.
/// </summary>
internal sealed class CastRoleRowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>The preference choices the editor offers, in display order.</summary>
    public static readonly CastingPreference[] PreferenceChoices =
        [CastingPreference.Male, CastingPreference.Female, CastingPreference.Unrestricted];

    /// <summary>Instance view of the choices for the row template's ItemsSource binding.</summary>
    public IReadOnlyList<CastingPreference> PreferenceOptions { get; } = PreferenceChoices;

    private readonly Func<CastRoleRowViewModel, CastingPreference, bool> _setPreference;
    private readonly Action<CastRoleRowViewModel> _resetPreference;
    private readonly Func<bool> _canAssign;

    private string _assignmentText;
    private string _providerText;
    private string _provenanceText;
    private string _problemText;
    private string _fallbackText;
    private CastingPreference _preference;
    private PreferenceSource _preferenceSource;

    public CastRoleRowViewModel(
        CastRole role,
        CastAssignment? assignment,
        string? problemText,
        VoiceReference? fallback,
        bool isFirstCharacter,
        Func<CastRoleRowViewModel, CastingPreference, bool> setPreference,
        Action<CastRoleRowViewModel> resetPreference,
        Action<CastRoleRowViewModel> assign,
        Func<bool> canAssign)
    {
        Role = role;
        _assignmentText = assignment is null
            ? "not chosen"
            : $"{assignment.Voice.VoiceId} ({assignment.Voice.Provider})";
        _providerText = assignment is null ? "" : assignment.Voice.Provider;
        _provenanceText = assignment is null ? "" : ProvenanceLabel(assignment.Provenance);
        _problemText = problemText ?? "";
        _fallbackText = FallbackLabel(fallback);
        _preference = role.Preference ?? CastingPreference.Unrestricted;
        _preferenceSource = role.PreferenceSource;
        IsFirstCharacter = isFirstCharacter;
        _setPreference = setPreference;
        _resetPreference = resetPreference;
        _canAssign = canAssign;
        AssignCommand = new RelayCommand(() => assign(this), canAssign);
        ResetPreferenceCommand = new RelayCommand(
            () => _resetPreference(this),
            () => IsPreferenceEditable && PreferenceSource == PreferenceSource.User);
    }

    public CastRole Role { get; }

    public CastRoleKind Kind => Role.Kind;

    public bool IsCharacter => Role.Kind == CastRoleKind.Character;

    /// <summary>
    /// True while the preference editor applies and may be used: character roles only, and never
    /// once the cast is frozen, which is the same gate the Assign and Reset commands read.
    /// </summary>
    public bool IsPreferenceEditable => IsCharacter && _canAssign();

    /// <summary>True on the first character row, which visually separates the ranked characters
    /// from the narrator and unknown speaker above them.</summary>
    public bool IsFirstCharacter { get; }

    public string DisplayName => Role.DisplayName;

    public int PassageCount => Role.PassageCount;

    public string Summary => IsCharacter
        ? $"{Role.DisplayName} — {Role.PassageCount} {(Role.PassageCount == 1 ? "dialogue passage" : "dialogue passages")}"
        : Role.DisplayName;

    /// <summary>Stable per-role UIA identity, so automation and assistive tools address one role exactly.</summary>
    public string RoleAutomationId => $"CastingRoleRow:{Role.RoleKey}";

    /// <summary>The current voice assignment's display name with its provider-qualified identity, or "not chosen".</summary>
    public string AssignmentText
    {
        get => _assignmentText;
        private set
        {
            if (_assignmentText == value) return;
            _assignmentText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AssignmentText)));
        }
    }

    /// <summary>The provider id of the current voice, empty while the role holds no voice.</summary>
    public string ProviderText
    {
        get => _providerText;
        private set
        {
            if (_providerText == value) return;
            _providerText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ProviderText)));
        }
    }

    /// <summary>How the current assignment was chosen: "auto" for a randomize choice, "yours" for
    /// a manual one, empty while the role is unassigned.</summary>
    public string ProvenanceText
    {
        get => _provenanceText;
        private set
        {
            if (_provenanceText == value) return;
            _provenanceText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ProvenanceText)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasAssignmentMark)));
        }
    }

    /// <summary>True while the role holds a voice, so the row shows its provenance mark beside it.</summary>
    public bool HasAssignmentMark => _provenanceText.Length > 0;

    private static string ProvenanceLabel(VoiceProvenance provenance) =>
        provenance == VoiceProvenance.Automatic ? "auto" : "yours";

    /// <summary>The role's readiness problem reason from the workflow, or empty when the role is valid.</summary>
    public string ProblemText
    {
        get => _problemText;
        private set
        {
            if (_problemText == value) return;
            _problemText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ProblemText)));
        }
    }

    /// <summary>
    /// The reserved voice this role's chunks switch to when its assigned provider fails, written
    /// as its identity and provider, or empty when the role has no fallback: the reserved rows
    /// themselves, and every role whose provider does not declare that a cast using it requires
    /// fallback voices.
    /// </summary>
    public string FallbackText
    {
        get => _fallbackText;
        private set
        {
            if (_fallbackText == value) return;
            _fallbackText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(FallbackText)));
        }
    }

    private static string FallbackLabel(VoiceReference? fallback) =>
        fallback is null ? "" : $"fallback: {fallback.VoiceId} ({fallback.Provider})";

    /// <summary>Retargets the voice picker to this role.</summary>
    public System.Windows.Input.ICommand AssignCommand { get; }

    /// <summary>True while this role's assignment can be retargeted; false once the cast is frozen.</summary>
    public bool CanAssign => _canAssign();

    /// <summary>
    /// The casting preference the editor shows; character roles start from the workflow's
    /// evidence suggestion. Setting it commits through the workflow and never touches assignments.
    /// </summary>
    public CastingPreference Preference
    {
        get => _preference;
        set
        {
            if (_preference == value) return;
            _preference = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Preference)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PreferenceChipText)));
            if (!_setPreference(this, value))
                return;
            PreferenceSource = PreferenceSource.User;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Where the shown preference came from: the pronoun evidence, the user's choice, or nowhere.</summary>
    public PreferenceSource PreferenceSource
    {
        get => _preferenceSource;
        private set
        {
            if (_preferenceSource == value) return;
            _preferenceSource = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PreferenceSource)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(SourceText)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PreferenceChipText)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsPreferenceResettable)));
        }
    }

    /// <summary>The source label beside the editor: "from pronouns", "yours", or empty when neither applies.</summary>
    public string SourceText => PreferenceSource switch
    {
        PreferenceSource.Pronouns => "from pronouns",
        PreferenceSource.User => "yours",
        _ => "",
    };

    /// <summary>
    /// The selected-role strip's one chip: the shown preference with its source when it has one.
    /// The strip reads this instead of stitching the two values itself, so the chip and the
    /// editor can never disagree.
    /// </summary>
    public string PreferenceChipText =>
        SourceText.Length > 0 ? $"{Preference} · {SourceText}" : Preference.ToString();

    /// <summary>True while the shown preference is the user's own pick and can be handed back to the evidence.</summary>
    public bool IsPreferenceResettable => IsPreferenceEditable && PreferenceSource == PreferenceSource.User;

    /// <summary>Clears the user's pick through the workflow and shows the preference the evidence now gives.</summary>
    public ICommand ResetPreferenceCommand { get; }

    /// <summary>
    /// Shows a preference the workflow already decided, without committing an edit through the
    /// delegate: used when a reset lands a fresh read on this row.
    /// </summary>
    public void ShowPreference(CastingPreference preference, PreferenceSource source)
    {
        if (_preference != preference)
        {
            _preference = preference;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Preference)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PreferenceChipText)));
        }
        PreferenceSource = source;
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Re-syncs the mirrored assignment, readiness, and fallback state from the workflow.</summary>
    public void Sync(CastAssignment? assignment, string? problemText, VoiceReference? fallback)
    {
        AssignmentText = assignment is null
            ? "not chosen"
            : $"{assignment.Voice.VoiceId} ({assignment.Voice.Provider})";
        ProviderText = assignment is null ? "" : assignment.Voice.Provider;
        ProvenanceText = assignment is null ? "" : ProvenanceLabel(assignment.Provenance);
        ProblemText = problemText ?? "";
        FallbackText = FallbackLabel(fallback);
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
