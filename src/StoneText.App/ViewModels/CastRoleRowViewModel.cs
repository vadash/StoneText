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

    private readonly Action<CastRoleRowViewModel, CastingPreference> _setPreference;
    private readonly Func<bool> _canAssign;

    private string _assignmentText;
    private string _providerText;
    private string _provenanceText;
    private string _problemText;
    private string _fallbackText;
    private CastingPreference _preference;

    public CastRoleRowViewModel(
        CastRole role,
        CastAssignment? assignment,
        string? problemText,
        VoiceReference? fallback,
        bool isFirstCharacter,
        Action<CastRoleRowViewModel, CastingPreference> setPreference,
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
        IsFirstCharacter = isFirstCharacter;
        _setPreference = setPreference;
        _canAssign = canAssign;
        AssignCommand = new RelayCommand(() => assign(this), canAssign);
    }

    public CastRole Role { get; }

    public CastRoleKind Kind => Role.Kind;

    public bool IsCharacter => Role.Kind == CastRoleKind.Character;

    public bool IsPreferenceEditable => IsCharacter;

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

    /// <summary>How the current assignment was chosen: "manual" or "automatic", empty while the role is unassigned.</summary>
    public string ProvenanceText
    {
        get => _provenanceText;
        private set
        {
            if (_provenanceText == value) return;
            _provenanceText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ProvenanceText)));
        }
    }

    private static string ProvenanceLabel(VoiceProvenance provenance) =>
        provenance == VoiceProvenance.Automatic ? "automatic" : "manual";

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
            _setPreference(this, value);
        }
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
