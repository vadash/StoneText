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
    private bool _drainingConversionForClose;
    private bool _drainingAnalysisForClose;

    public MainWindow(BookWorkflow workflow, TtsProviderRegistry providers)
    {
        InitializeComponent();
        _workflow = workflow;
        _model = new MainWindowViewModel(workflow, providers, action => Dispatcher.Invoke(action));
        _model.PickEpubPath = PickEpubPath;
        _model.ImportFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.AnalysisFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.ConversionFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.Casting.PreviewFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        _model.Casting.RefreshFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        DataContext = _model;
    }

    /// <summary>
    /// Graceful shutdown first: closing stops any running preview so the player closes before its
    /// file is deleted, then drains a running conversion and then a running analysis, holding the
    /// window open until each has fully settled. A conversion drain cancels synthesis through the
    /// worker's real cancel path and lets every running request settle before the process ends, so
    /// no Edge child outlives the window and no late chunk commits.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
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
            return;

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
