using System.Windows.Input;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// One speaking role on the casting screen: the narrator, the two fallback reservations, and the
/// unknown speaker first, then the ranked characters with their dialogue-passage counts. The row
/// mirrors the workflow's state — its current manual voice assignment and its readiness problem —
/// and holds no casting policy of its own. Selecting the row retargets the screen's one picker to
/// this role, and a voice pick then lands on it. Character rows also expose their casting
/// preference as a read-only chip, while the selected-role strip carries the editor that commits
/// through the workflow and never rewrites assignments. Rows are rebuilt when the workflow's role
/// list changes; assignment and problem updates arrive through <see cref="Sync"/> so an assignment
/// never rebuilds the collections a view is iterating.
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
    private readonly Func<bool> _canEdit;

    private string _assignmentText;
    private string _provenanceText;
    private string _problemText;
    private CastingPreference _preference;
    private PreferenceSource _preferenceSource;
    private string _accessibleName;

    public CastRoleRowViewModel(
        CastRole role,
        CastAssignment? assignment,
        VoiceCatalogRecord? assignmentRecord,
        string? problemText,
        bool isFirstCharacter,
        Func<CastRoleRowViewModel, CastingPreference, bool> setPreference,
        Action<CastRoleRowViewModel> resetPreference,
        Func<bool> canEdit)
    {
        Role = role;
        _assignmentText = assignment is null
            ? "not chosen"
            : VoiceDisplay.AssignmentLabel(assignment.Voice, assignmentRecord);
        _provenanceText = assignment is null ? "" : ProvenanceLabel(assignment.Provenance);
        _problemText = problemText ?? "";
        _preference = role.Preference ?? CastingPreference.Unrestricted;
        _preferenceSource = role.PreferenceSource;
        IsFirstCharacter = isFirstCharacter;
        _setPreference = setPreference;
        _resetPreference = resetPreference;
        _canEdit = canEdit;
        _accessibleName = BuildAccessibleName();
        ResetPreferenceCommand = new RelayCommand(
            () => _resetPreference(this),
            () => IsPreferenceEditable && PreferenceSource == PreferenceSource.User);
    }

    public CastRole Role { get; }

    public CastRoleKind Kind => Role.Kind;

    public bool IsCharacter => Role.Kind == CastRoleKind.Character;

    /// <summary>
    /// True while the preference editor applies and may be used: character roles only, and never
    /// once the cast is frozen, which is the same gate the Reset command and the selected-role
    /// strip's editor read.
    /// </summary>
    public bool IsPreferenceEditable => IsCharacter && _canEdit();

    /// <summary>True on the first character row, which visually separates the ranked characters
    /// from the narrator and unknown speaker above them.</summary>
    public bool IsFirstCharacter { get; }

    public string DisplayName => Role.DisplayName;

    public int PassageCount => Role.PassageCount;

    /// <summary>Stable per-role UIA identity, so automation and assistive tools address one role exactly.</summary>
    public string RoleAutomationId => $"CastingRoleRow:{Role.RoleKey}";

    /// <summary>The current voice assignment's display name with its provider-qualified identity, or "not chosen".</summary>
    public string AssignmentText => _assignmentText;

    /// <summary>How the current assignment was chosen: "auto" for a randomize choice, "yours" for
    /// a manual one, empty while the role is unassigned.</summary>
    public string ProvenanceText => _provenanceText;

    /// <summary>
    /// The row's one spoken name: the role, its assignment and how that assignment was chosen,
    /// plus the character's preference chip with its source. Assistive technology reads the state
    /// that the assignment mark and the preference chip only draw.
    /// </summary>
    public string AccessibleName => _accessibleName;

    private string BuildAccessibleName()
    {
        List<string> parts = [DisplayName, _assignmentText];
        if (_provenanceText.Length > 0)
            parts.Add(_provenanceText);
        if (IsCharacter)
            parts.Add(PreferenceChipText);
        return string.Join(", ", parts.Where(part => part.Length > 0));
    }

    private void RefreshAccessibleName()
    {
        string name = BuildAccessibleName();
        if (_accessibleName == name)
            return;
        _accessibleName = name;
        RaiseChanged(nameof(AccessibleName));
    }

    private void RaiseChanged(string name) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

    /// <summary>True while the role holds a voice, so the row shows its assignment mark beside it.</summary>
    public bool HasAssignmentMark => _provenanceText.Length > 0;

    private static string ProvenanceLabel(VoiceProvenance provenance) =>
        provenance == VoiceProvenance.Automatic ? "auto" : "yours";

    /// <summary>The role's readiness problem reason from the workflow, or empty when the role is valid.</summary>
    public string ProblemText => _problemText;

    /// <summary>
    /// The casting preference the strip's editor shows; character roles start from the workflow's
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
            RefreshAccessibleName();
            if (!_setPreference(this, value))
                return;
            PreferenceSource = PreferenceSource.User;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Where the shown preference came from: the pronoun evidence, the gender tag,
    /// the user's choice, or nowhere.</summary>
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
            RefreshAccessibleName();
        }
    }

    /// <summary>The source label beside the editor: "from pronouns", "from the gender tag",
    /// "yours", or empty when none applies.</summary>
    public string SourceText => PreferenceSource switch
    {
        PreferenceSource.Pronouns => "from pronouns",
        PreferenceSource.GenderTag => "from the gender tag",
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
            RefreshAccessibleName();
        }
        PreferenceSource = source;
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Re-syncs the mirrored assignment and readiness state from the workflow.</summary>
    public void Sync(CastAssignment? assignment, VoiceCatalogRecord? assignmentRecord, string? problemText)
    {
        string assignmentText = assignment is null
            ? "not chosen"
            : VoiceDisplay.AssignmentLabel(assignment.Voice, assignmentRecord);
        string provenanceText = assignment is null ? "" : ProvenanceLabel(assignment.Provenance);
        string normalizedProblem = problemText ?? "";
        if (_assignmentText != assignmentText)
        {
            _assignmentText = assignmentText;
            RaiseChanged(nameof(AssignmentText));
        }
        if (_provenanceText != provenanceText)
        {
            _provenanceText = provenanceText;
            RaiseChanged(nameof(ProvenanceText));
            RaiseChanged(nameof(HasAssignmentMark));
        }
        if (_problemText != normalizedProblem)
        {
            _problemText = normalizedProblem;
            RaiseChanged(nameof(ProblemText));
        }
        RefreshAccessibleName();
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
