using System.Windows.Input;
using StoneText.App.Activity;
using StoneText.App.Workflow;
using ActivityKind = StoneText.App.Activity.ActivityKind;

namespace StoneText.App.ViewModels;

internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private readonly Func<CarryOverReview, CancellationToken, Task<IReadOnlyList<CarryOverSemanticMatch>>>? _semanticMatcher;
    private bool _checkingCarryOverSemantic;
    private string _carryOverSemanticStatusText = "";
    private string _carryOverSemanticFailureText = "";

    public ICommand CheckUncertainCarryOverCommand { get; }

    public string CarryOverSemanticStatusText => _carryOverSemanticStatusText;
    public bool HasCarryOverSemanticStatus => _carryOverSemanticStatusText.Length > 0;
    public string CarryOverSemanticFailureText => _carryOverSemanticFailureText;
    public bool HasCarryOverSemanticFailure => _carryOverSemanticFailureText.Length > 0;

    private bool CanCheckCarryOverSemantic()
    {
        BookSnapshot current = _workflow.ReadSnapshot();
        return _semanticMatcher is not null
            && !_checkingCarryOverSemantic
            && CanEditCarryOver(current)
            && current.CarryOverReview!.Candidates.Any(candidate => candidate.SemanticEligible);
    }

    internal async Task CheckUncertainCarryOverAsync()
    {
        if (!CanCheckCarryOverSemantic())
            return;
        CarryOverReview review = _workflow.ReadSnapshot().CarryOverReview!;
        int count = CarryOverSemanticRunner.Candidates(review).Count;
        _checkingCarryOverSemantic = true;
        _carryOverSemanticStatusText = $"Checking {count} uncertain " + (count == 1 ? "candidate." : "candidates.");
        _carryOverSemanticFailureText = "";
        RaiseCarryOverSemanticState();
        Activity.BeginRun(ActivityScope.CarryOver, "Check uncertain carry-over");
        Activity.Note(ActivityKind.Progress, ActivityScope.CarryOver, _carryOverSemanticStatusText);
        Activity.SetProgress(0, _carryOverSemanticStatusText);
        bool failed = false;
        try
        {
            if (_llmEntryCount <= 0)
                throw new CarryOverSemanticException("No online LLM is configured for semantic carry-over checks.");
            IReadOnlyList<CarryOverSemanticMatch> matches = await _semanticMatcher!(review, CancellationToken.None).ConfigureAwait(true);
            IReadOnlyList<CarryOverSemanticMatch> validated = CarryOverSemanticRunner.Validate(review, matches);
            int promoted = _workflow.ApplyCarryOverSemanticMatches(review, validated);
            RefreshCarryOverScreen();
            Activity.SetProgress(100, "Semantic check complete.");
            _carryOverSemanticStatusText = promoted switch
            {
                0 => "Checked uncertain candidates; no additional Certain matches.",
                1 => "1 candidate promoted to Certain.",
                _ => $"{promoted} candidates promoted to Certain.",
            };
            Activity.Note(ActivityKind.Note, ActivityScope.CarryOver, _carryOverSemanticStatusText);
        }
        catch (Exception failure)
        {
            failed = true;
            _carryOverSemanticStatusText = "";
            _carryOverSemanticFailureText = failure.Message;
            Log.Error(failure, "Optional semantic carry-over check failed.");
            Activity.Note(ActivityKind.Error, ActivityScope.CarryOver, failure.Message);
        }
        finally
        {
            _checkingCarryOverSemantic = false;
            Activity.EndRun(failed ? ActivityKind.Error : ActivityKind.Note, failed ? "Semantic check failed." : "Semantic check complete.");
            RaiseCarryOverSemanticState();
        }
    }

    private void RaiseCarryOverSemanticState()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CarryOverSemanticStatusText)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasCarryOverSemanticStatus)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CarryOverSemanticFailureText)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasCarryOverSemanticFailure)));
        CommandManager.InvalidateRequerySuggested();
    }
}
