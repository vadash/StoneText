using System.Windows.Input;
using StoneText.App.VoiceFix;

namespace StoneText.App.ViewModels;

/// <summary>
/// The fix-up stop: the one LLM pass over the merged analysis, the explicit Skip that keeps the
/// BookNLP voices, and the cancel that keeps every validated block for the next run. The pane is a
/// projection of the workflow's stage, so the rail, the pane, and casting cannot disagree about
/// whether the voices were corrected; only a settled stage lets casting and a conversion start.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private string _voiceFixPaneText = "";
    private string _voiceFixStageError = "";
    private string _voiceFixCaughtError = "";

    /// <summary>Runs the pass over the merged analysis; enabled by <see cref="CanRunVoiceFix"/>.</summary>
    public ICommand RunVoiceFixCommand { get; }

    /// <summary>Records the explicit uncorrected answer and advances; enabled by <see cref="CanSkipVoiceFix"/>.</summary>
    public ICommand SkipVoiceFixCommand { get; }

    /// <summary>Cancels the pass in flight and settles nothing; enabled only while it runs.</summary>
    public ICommand CancelVoiceFixCommand { get; }

    /// <summary>Whether at least one LLM entry loaded; zero is the silent offline default.</summary>
    public bool HasVoiceFixEntries => _workflow.VoiceFixEntryCount > 0;

    /// <summary>How many LLM entries the env file loaded, in failover order.</summary>
    public int VoiceFixEntryCount => _workflow.VoiceFixEntryCount;

    /// <summary>The pane's one line naming how many entries a run would use.</summary>
    public string VoiceFixEntryText => VoiceFixEntryCount == 1
        ? "1 LLM entry loaded"
        : $"{VoiceFixEntryCount} LLM entries loaded";

    /// <summary>Whether a pass holds the roster; review, casting, and conversion refuse meanwhile.</summary>
    public bool IsVoiceFixRunning => _workflow.ReadSnapshot().VoiceFix.IsRunning;

    /// <summary>The pane's progress line: block x of y, the corrections applied, and the entry in use.</summary>
    public string VoiceFixPaneText => _voiceFixPaneText;

    /// <summary>
    /// The pane's failure line. A gate exception from the press wins over the stage's own error
    /// until the next run, because it names why that press never reached the pass at all.
    /// </summary>
    public string VoiceFixErrorText =>
        _voiceFixCaughtError.Length > 0 ? _voiceFixCaughtError : _voiceFixStageError;

    /// <summary>Whether the pane shows its failure line.</summary>
    public bool HasVoiceFixError => VoiceFixErrorText.Length > 0;

    /// <summary>
    /// The press needs a committed analysis with analysis idle, an unlocked book, a loaded entry,
    /// no pass in flight, and no staged merge: a correction is a review write, and leaving Review
    /// for the stage would clear a waiting merge.
    /// </summary>
    private bool CanRunVoiceFix =>
        CanEditReview && !IsMergeStaged && HasVoiceFixEntries && !IsVoiceFixRunning;

    /// <summary>
    /// Skip settles the stage, so an already-settled stage refuses it; a pass in flight must be
    /// cancelled first because Cancel settles nothing.
    /// </summary>
    private bool CanSkipVoiceFix =>
        CanEditReview && !IsVoiceFixRunning && !_workflow.ReadSnapshot().VoiceFix.Settled;

    /// <summary>
    /// Runs one pass off the dispatcher and publishes its stage when it returns. The progress feed
    /// is constructed on the UI thread, so every report lands there; a completed pass advances to
    /// Carry-over, while a cancel or an abort leaves the user on the pane with the stage unsettled.
    /// </summary>
    private async Task RunVoiceFixAsync()
    {
        _voiceFixCaughtError = "";
        Raise(nameof(VoiceFixErrorText));
        Raise(nameof(HasVoiceFixError));
        var progress = new Progress<VoiceFixProgress>(ApplyVoiceFixProgress);
        try
        {
            bool completed = await Task.Run(
                () => _workflow.RunVoiceFixAsync(progress, CancellationToken.None)).ConfigureAwait(true);
            PublishVoiceFixStage();
            Casting.RefreshRoles();
            CommandManager.InvalidateRequerySuggested();
            if (completed && ActiveScreen == AppScreen.FixUp)
                ShowScreen(AppScreen.CarryOver);
        }
        catch (Exception exception)
        {
            // A gate refusal never reached the pass, so the stage holds no error of its own: this
            // message is the whole answer, and the next press clears it.
            _voiceFixCaughtError = exception.Message;
            PublishVoiceFixStage();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Records the explicit uncorrected answer through the workflow, repaints the stage and the
    /// casting rows it gates, then advances. The line Casting carries afterwards is the only
    /// relabel of the voices, and nothing about the book's spans or voices changes.
    /// </summary>
    private void SkipVoiceFix()
    {
        _workflow.SkipVoiceFix();
        _voiceFixCaughtError = "";
        PublishVoiceFixStage();
        Casting.RefreshRoles();
        CommandManager.InvalidateRequerySuggested();
        ShowScreen(AppScreen.CarryOver);
    }

    /// <summary>
    /// Stores one live progress report. A late report after the stage settled is ignored: the
    /// stage is the truth, and <see cref="PublishVoiceFixStage"/> repaints from it once the pass
    /// returns.
    /// </summary>
    private void ApplyVoiceFixProgress(VoiceFixProgress update)
    {
        if (!_workflow.ReadSnapshot().VoiceFix.IsRunning)
            return;
        _voiceFixPaneText = update.PaneText;
        _voiceFixStageError = update.Error ?? "";
        Raise(nameof(VoiceFixPaneText));
        Raise(nameof(VoiceFixErrorText));
        Raise(nameof(HasVoiceFixError));
        Raise(nameof(IsVoiceFixRunning));
        Raise(nameof(VoiceFixScreenStatus));
    }

    /// <summary>
    /// One snapshot repaints every voice-fix line: the pane, both error sources, the entry count,
    /// the running flag, the rail line, and the review gate that follows the running flag.
    /// </summary>
    private void PublishVoiceFixStage()
    {
        VoiceFixStage stage = _workflow.ReadSnapshot().VoiceFix;
        _voiceFixPaneText = stage.PaneText;
        _voiceFixStageError = stage.Progress.Error ?? "";
        Raise(nameof(VoiceFixPaneText));
        Raise(nameof(VoiceFixErrorText));
        Raise(nameof(HasVoiceFixError));
        Raise(nameof(IsVoiceFixRunning));
        Raise(nameof(HasVoiceFixEntries));
        Raise(nameof(VoiceFixEntryCount));
        Raise(nameof(VoiceFixEntryText));
        Raise(nameof(VoiceFixScreenStatus));
        Raise(nameof(CanEditReview));
    }
}
