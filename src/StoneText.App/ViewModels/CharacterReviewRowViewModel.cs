using StoneText.App.Analysis;

namespace StoneText.App.ViewModels;

/// <summary>
/// One review row: rank, selection for the rename/merge commands, an editable proposed name,
/// passage count, aliases, and up to three source-span dialogue samples taken verbatim from the
/// book text. CharacterId and OriginalIds are the read-only stable identity and merge membership;
/// only the proposed name is user-editable, and the view model commits it through the workflow.
/// </summary>
internal sealed class CharacterReviewRowViewModel(CharacterReview character, int rank)
    : System.ComponentModel.INotifyPropertyChanged
{
    private const int MaxSamples = 3;

    private bool _isSelected;
    private string _proposedName = character.DisplayName;

    public int Rank { get; } = rank;

    /// <summary>The stable analysis identity; a merged row keeps its smallest member identity.</summary>
    public string CharacterId => character.CharacterId;

    /// <summary>Every original identity this row carries; the merge membership the later snapshot reads.</summary>
    public IReadOnlyList<string> OriginalIds => character.OriginalIds;

    /// <summary>Stable per-row UIA identity, so automation and assistive tools address one row exactly.</summary>
    public string RowAutomationId => $"ReviewRow:{CharacterId}";

    public string Name => character.DisplayName;

    public int PassageCount => character.PassageCount;

    public string Aliases => string.Join(", ", character.Aliases);

    /// <summary>Up to three dialogue samples, each the exact source text of one mapped span.</summary>
    public IReadOnlyList<string> Samples =>
        character.Samples.Count <= MaxSamples ? character.Samples : character.Samples.Take(MaxSamples).ToArray();

    /// <summary>
    /// Row selection for the explicit rename/merge commands. The view model watches this property
    /// to requery the command gates: rename needs exactly one selected row, merge two or more.
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    /// <summary>The display name the rename command commits; rebuilt rows re-sync to the current name.</summary>
    public string ProposedName
    {
        get => _proposedName;
        set
        {
            if (_proposedName == value) return;
            _proposedName = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ProposedName)));
        }
    }

    public string Summary
    {
        get
        {
            var text = new System.Text.StringBuilder();
            text.Append(Rank).Append(". ").Append(Name).Append(" — ")
                .Append(PassageCount).Append(PassageCount == 1 ? " dialogue passage" : " dialogue passages");
            if (Aliases.Length > 0)
                text.Append(" — aliases: ").Append(Aliases);
            return text.ToString();
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
