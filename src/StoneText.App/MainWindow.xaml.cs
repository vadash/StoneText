using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using StoneText.App.Speech;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;

namespace StoneText.App;

public partial class MainWindow : Window
{
    private readonly BookWorkflow _workflow;
    private readonly MainWindowViewModel _model;
    private VoiceAssignmentWindow? _assignmentWindow;
    private bool _drainingConversionForClose;
    private bool _drainingAnalysisForClose;

    public MainWindow(BookWorkflow workflow, TtsProviderRegistry providers)
    {
        InitializeComponent();
        Title = $"StoneText {typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "unknown"}";
        _workflow = workflow;
        _model = new MainWindowViewModel(workflow, providers, action => Dispatcher.Invoke(action));
        _model.PickEpubPath = PickEpubPath;
        _model.AnalysisFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.ConversionFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.Casting.PreviewFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.Casting.RefreshFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.Casting.AssignmentModalChanged += OnAssignmentModalChanged;
        // The one automatic catalog read, after the provider availability check the registry
        // already made at startup, so warm-up fills the cache while the user imports and analyzes.
        Loaded += (_, _) => _model.Start();
        DataContext = _model;
    }

    /// <summary>
    /// One modeless assignment window, created on first open and reused after. The view model
    /// owns the open flag, so closing the window by its own button, by a modal assign, or by the
    /// window chrome all route back through <see cref="CastingViewModel.CloseAssignmentCommand"/>.
    /// </summary>
    private void OnAssignmentModalChanged(bool open)
    {
        if (!open)
        {
            CloseAssignmentWindow();
            return;
        }

        if (_assignmentWindow is null)
        {
            _assignmentWindow = new VoiceAssignmentWindow(_model.Casting) { Owner = this };
            _assignmentWindow.Closed += OnAssignmentWindowClosed;
        }

        _assignmentWindow.Show();
        _assignmentWindow.Activate();
    }

    private void OnAssignmentWindowClosed(object? sender, EventArgs e)
    {
        // Nulled before routing back through the view model: the close below re-enters
        // OnAssignmentModalChanged, which must not Close an already closed window.
        _assignmentWindow = null;
        if (_model.Casting.IsAssignmentModalOpen)
            _model.Casting.CloseAssignmentCommand.Execute(null);
    }

    /// <summary>
    /// The view model raises the modal event only on a change, so a second click while the window
    /// is already open would otherwise leave it buried behind the main window. Click precedes the
    /// command, so this only raises the window that exists; opening stays the command's job.
    /// </summary>
    private void OnAssignVoicesClicked(object sender, RoutedEventArgs e) => _assignmentWindow?.Activate();

    private void CloseAssignmentWindow()
    {
        VoiceAssignmentWindow? window = _assignmentWindow;
        if (window is null)
            return;
        _assignmentWindow = null;
        window.Close();
    }

    /// <summary>
    /// Graceful shutdown first: closing cancels the background warm-up and waits for it, so its
    /// provider children are reaped before the preview and conversion drain; then it stops any
    /// running preview so the player closes before its file is deleted, then drains a running
    /// conversion and then a running analysis, holding the window open until each has fully
    /// settled. A conversion drain cancels synthesis through the worker's real cancel path and
    /// lets every running request settle before the process ends, so no Edge child outlives the
    /// window and no late chunk commits.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        _model.Casting.StopWarmup();
        _model.Casting.StopPreview();
        if (_model.IsConverting)
        {
            // A second close during the drain is canceled too: the window may only close once the
            // conversion has fully settled, whatever the user clicks while synthesis runs.
            e.Cancel = true;
            if (_drainingConversionForClose)
                return;
            _drainingConversionForClose = true;
            _model.SuppressConversionFailures = true;
            _workflow.ConversionSettled += OnConversionSettledForClose;
            _workflow.CancelConversion();
            return;
        }

        if (!_model.IsAnalyzing)
        {
            // Closing for real: no modal can open after this, and the owned window must not
            // outlive its owner.
            _model.Casting.AssignmentModalChanged -= OnAssignmentModalChanged;
            CloseAssignmentWindow();
            return;
        }

        // A second close during the drain is canceled too: the window may only close once the
        // analysis has fully settled, whatever the user clicks while the worker is running.
        e.Cancel = true;
        if (_drainingAnalysisForClose)
            return;

        _drainingAnalysisForClose = true;
        _model.SuppressAnalysisFailures = true;
        _workflow.AnalysisSettled += OnAnalysisSettledForClose;
        _workflow.CancelAnalysis();
    }

    private void OnConversionSettledForClose()
    {
        _workflow.ConversionSettled -= OnConversionSettledForClose;
        Dispatcher.BeginInvoke(Close);
    }

    private void OnAnalysisSettledForClose()
    {
        _workflow.AnalysisSettled -= OnAnalysisSettledForClose;
        Dispatcher.BeginInvoke(Close);
    }

    /// <summary>
    /// The whole window is the drop target for one EPUB, so a drop is the same request as the
    /// Import button. Only a file payload gets the copy cursor; the view model decides whether the
    /// payload itself is acceptable.
    /// </summary>
    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 }
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            await _model.DropAsync(paths);
    }

    /// <summary>Selection is the view's, so the view requeries the parameter-driven command gates.</summary>
    private void OnReviewListSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        CommandManager.InvalidateRequerySuggested();

    private string? PickEpubPath()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import EPUB",
            Filter = "EPUB books (*.epub)|*.epub|All files (*.*)|*.*",
            // Start in the directory the app was launched from, not the shell's per-executable
            // last-visited folder, so the picker is predictable when StoneText is started from
            // a book folder.
            InitialDirectory = Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
