using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;

namespace StoneText.App;

public partial class MainWindow : Window
{
    private readonly BookWorkflow _workflow;
    private readonly WindowPlacementStore _placement;
    private readonly MainWindowViewModel _model;
    private bool _drainingConversionForClose;
    private bool _drainingAnalysisForClose;

    public MainWindow(BookWorkflow workflow, TtsProviderRegistry providers)
    {
        InitializeComponent();
        _placement = new WindowPlacementStore(workflow.DataRoot);
        RestorePlacement();
        Title = $"StoneText {typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "unknown"}";
        _workflow = workflow;
        _model = new MainWindowViewModel(workflow, providers, action => Dispatcher.Invoke(action));
        _model.PickEpubPath = PickEpubPath;
        _model.Casting.PropertyChanged += OnCastingPropertyChanged;
        // Every failure is a non-modal line on its owning screen; the window subscribes to none of
        // them, so no message box can open over the window.
        // The one automatic catalog read, after the provider availability check the registry
        // already made at startup, so warm-up fills the cache while the user imports and analyzes.
        Loaded += (_, _) => _model.Start();
        DataContext = _model;
    }

    /// <summary>
    /// Restores the saved normal rectangle clamped onto the virtual screen, and the maximized
    /// state only while that normal rectangle is still wholly on screen. With no readable saved
    /// placement the XAML's centered default stands, and a failed restore never blocks startup.
    /// </summary>
    private void RestorePlacement()
    {
        try
        {
            var screen = new ScreenBounds(
                SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight);
            WindowPlacement? saved = _placement.Load();
            if (saved is null)
                return;

            WindowPlacement placement = WindowPlacementRules.Clamp(saved, screen);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = placement.Left;
            Top = placement.Top;
            Width = placement.Width;
            Height = placement.Height;
            if (saved.Maximized && WindowPlacementRules.NormalRectangleIsOnScreen(saved, screen))
                WindowState = WindowState.Maximized;
        }
        catch (Exception)
        {
            // Placement is cosmetic: whatever the window geometry API throws, startup continues.
        }
    }

    /// <summary>The normal rectangle is what a maximized or minimized window returns to, so it is what gets saved.</summary>
    private void SavePlacement()
    {
        Rect bounds = RestoreBounds;
        bool maximized = WindowState == WindowState.Maximized;
        _placement.Save(bounds.IsEmpty
            ? new WindowPlacement(Left, Top, ActualWidth, ActualHeight, maximized)
            : new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, maximized));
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

        // Closing for real: the warm-up and any preview are stopped above, so nothing app-owned
        // outlives the window.
        if (!_model.IsAnalyzing)
        {
            _model.Casting.PropertyChanged -= OnCastingPropertyChanged;
            SavePlacement();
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
    /// Speaks the Casting screen's one announcement through the window's one live region: the
    /// sentence becomes the region's name, then the region raises the live-region event. The screen
    /// publishes one sentence per real state transition and never an empty one.
    /// </summary>
    private void OnCastingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CastingViewModel.LiveAnnouncementText))
            return;
        string text = _model.Casting.LiveAnnouncementText;
        if (text.Length == 0)
            return;
        AutomationProperties.SetName(CastingLiveRegion, text);
        AutomationPeer? peer = UIElementAutomationPeer.FromElement(CastingLiveRegion)
            ?? UIElementAutomationPeer.CreatePeerForElement(CastingLiveRegion);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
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
