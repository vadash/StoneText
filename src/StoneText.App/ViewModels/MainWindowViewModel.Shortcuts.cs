using System.Windows.Input;

namespace StoneText.App.ViewModels;

/// <summary>
/// The command surface behind the window's gestures: the active page's one primary action, the
/// Escape dismissal of whichever staged bar stands, and the Space toggle of a chapter row. The
/// window binds these; this type only routes to the commands each screen already exposes.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>
    /// The active page's single primary action: Analyze on Book, the Review page's own forward
    /// move to Casting (or its empty state's Go to Book), Start or Resume on Conversion, and
    /// Casting's move to Conversion once its cast is ready. A page without a primary action, or
    /// whose routed command cannot run, refuses the gesture.
    /// </summary>
    public ICommand PrimaryActionCommand { get; }

    /// <summary>
    /// Escape: dismisses the staged Replace bar while it stands, otherwise the staged merge. The
    /// command refuses while neither bar stands, so Escape never moves an unrelated surface.
    /// </summary>
    public ICommand DismissStagedBarCommand { get; }

    /// <summary>
    /// Space on the chapter list: flips the received row's inclusion through the row's own gated
    /// setter, which republishes the count line. A selection parameter acts on its first chapter
    /// row, because the window hands the list's selection to the command.
    /// </summary>
    public ICommand ToggleChapterInclusionCommand { get; }

    private ICommand? PrimaryRoute() => ActiveScreen switch
    {
        AppScreen.Book => AnalyzeCommand,
        AppScreen.Review => HasReviewRows ? ShowCastingCommand : ShowBookCommand,
        AppScreen.Casting => Casting.IsReady ? ShowConversionCommand : null,
        AppScreen.Conversion => IsRecoveryOffered ? ResumeConversionCommand : StartConversionCommand,
        _ => null,
    };

    private bool CanRunPrimaryAction() => PrimaryRoute() is { } route && route.CanExecute(null);

    private void RunPrimaryAction()
    {
        if (PrimaryRoute() is not { } route || !route.CanExecute(null))
            return;
        route.Execute(null);
    }

    private ICommand? StagedBarDismissal() =>
        IsReplaceStaged ? DismissReplaceCommand : IsMergeStaged ? DismissMergeCommand : null;

    private bool CanDismissStagedBar() => StagedBarDismissal() is not null;

    private void DismissStagedBar()
    {
        if (StagedBarDismissal() is not { } command || !command.CanExecute(null))
            return;
        command.Execute(null);
    }

    private bool CanToggleChapterInclusion(object? parameter) =>
        CanEditInclusion && ChapterRowOf(parameter) is not null;

    private void ToggleChapterInclusion(object? parameter)
    {
        if (!CanEditInclusion || ChapterRowOf(parameter) is not { } row)
            return;
        row.Included = !row.Included;
    }

    private static ChapterRowViewModel? ChapterRowOf(object? parameter) => parameter switch
    {
        ChapterRowViewModel row => row,
        System.Collections.IEnumerable rows => rows.OfType<ChapterRowViewModel>().FirstOrDefault(),
        _ => null,
    };
}
