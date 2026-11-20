using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using StoneText.App.Audio;
using StoneText.App.Controls;
using StoneText.App.Persistence;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App;

public partial class MainWindow : Window
{
    /// <summary>The dock's height while collapsed: the header and the progress track only.</summary>
    private const double ActivityCollapsedHeight = 36;

    /// <summary>The chapter list's height at the 1140x700 restored floor: eight rows, never the whole book.</summary>
    private const double ChapterListFloorHeight = 320;

    /// <summary>The chapter list's share of the window height above that floor, so a maximized window shows more rows.</summary>
    private const double ChapterListHeightFraction = 0.45;

    private readonly BookWorkflow _workflow;
    private readonly WindowPlacementStore _placement;
    private AppTheme _theme;
    private readonly MainWindowViewModel _model;
    private bool _drainingConversionForClose;
    private bool _drainingAnalysisForClose;
    private bool _scrollingToLatest;
    private bool _suppressFollowScroll;

    internal MainWindow(
        BookWorkflow workflow,
        TtsProviderRegistry providers,
        ConfigDocument document,
        ProcessorTopology topology,
        ApplicationFolder folder)
    {
        _placement = new WindowPlacementStore(workflow.DataRoot);
        SavedWindowState? state = _placement.Load();
        _theme = state?.ThemeMode ?? AppTheme.Dark;
        Application.Current.ThemeMode = _theme == AppTheme.Light ? ThemeMode.Light : ThemeMode.Dark;
        ThemePalette.Apply(_theme);
        InitializeComponent();
        FocusModality.Track(this);
        RestorePlacement(state?.Placement);
        Title = $"StoneText {typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "unknown"}";
        _workflow = workflow;
        // The entry count is read once beside the executable, in line order, so the source
        // choice disables online from the first paint instead of failing a run mid-analysis.
        // The shared transport lives with the window: one client for every online run, never
        // per run, and each run still gets its own wire over the live entries.
        var llmEntries = new Analysis.Online.LlmEntryCounter(folder.Root);
        int entryCount = llmEntries.Count();
        System.Net.Http.HttpClient sharedLlm = Analysis.Online.OnlineWireClient.CreateHttpClient();
        var workerLoadProbe = new Analysis.WorkerLoadProbe();
        _model = new MainWindowViewModel(
            workflow,
            providers,
            action => Dispatcher.Invoke(action),
            new SettingsViewModel(document, topology),
            new WaveOutPreviewPlayer(
                () => new BundledPreviewAudioDecoder(folder.ResolveFfmpeg()),
                () => new WinmmWaveOutDevice()),
            document,
            _theme == AppTheme.Dark,
            ApplyTheme,
            sttLaunch: new ViewModels.VoiceSttLaunch(folder.Root),
            llmEntryCount: () => entryCount,
            createOnlineRunner: () => new Analysis.Online.OnlineAnalysisRunner(
                (cap, appDirectory) => new Analysis.Online.OnlineWireClient(
                    sharedLlm,
                    Analysis.Online.OnlineEntry.Load(appDirectory),
                    cap,
                    appDirectory)),
            workerLoadProbe: workerLoadProbe.Sample);
        _model.PickEpubPath = PickEpubPath;
        _model.PickCarryOverPath = PickCarryOverPath;
        _model.PickVoiceAudioPath = PickVoiceAudioPath;
        _model.PickVoiceExportPath = PickVoiceExportPath;
        _model.PickVoiceImportPath = PickVoiceImportPath;
        _model.Settings.PickConfigImportPath = PickConfigImportPath;
        _model.Settings.PickConfigExportPath = PickConfigExportPath;
        FfmpegTools ffmpeg = folder.ResolveFfmpeg();
        _model.Settings.PreviewRunner = (policy, process) =>
            _model.Casting.PreviewProcessedAsync(policy, (source, chain) => RunPreviewChain(ffmpeg, source, chain));
        // The Test LLM probe runs over the shared transport and the live entries beside the
        // executable, first valid entry only, so the button proves the entry analysis uses.
        _model.Settings.ProbeRunner = cancellation => Analysis.Online.OnlineProbe.RunAsync(
            sharedLlm,
            Analysis.Online.OnlineEntry.Load(folder.Root),
            folder.Root,
            cancellation);
        _model.Casting.PropertyChanged += OnCastingPropertyChanged;
        // The dock restores its own open state and height, and every change is saved with the
        // window's placement so the next launch opens it the same way.
        ActivityDockState dockState = state?.Activity ?? ActivityDockState.Default;
        _model.Activity.IsExpanded = dockState.IsOpen;
        _model.Activity.Height = dockState.Height;
        _model.Activity.PropertyChanged += OnActivityPropertyChanged;
        ApplyDockLayout();
        ApplyChapterListLayout();
        SizeChanged += (_, _) => ApplyChapterListLayout();
        // Every failure is a non-modal line on its owning screen; the window subscribes to none of
        // them, so no message box can open over the window.
        // The one automatic catalog read, after the provider availability check the registry
        // already made at startup, so warm-up fills the cache while the user imports and analyzes.
        Loaded += (_, _) => _model.Start();
        // A file drop reaches a window either as an OLE drop (AllowDrop) or as the shell's
        // classic WM_DROPFILES message, depending on which drag the source runs; both are the
        // user dropping an EPUB, so both entries reach the one import request.
        SourceInitialized += (_, _) =>
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            DragAcceptFiles(handle, true);
            HwndSource.FromHwnd(handle)?.AddHook(OnWindowMessage);
        };
        DataContext = _model;
        InstallShortcuts();
    }

    /// <summary>
    /// Binds the window's gestures from the shared table. The XAML declares none, so the table
    /// stays the one home for the keys and every screen's shortcut reads it. A gesture carries
    /// modifiers, so a bare digit or letter never takes a key from a text field.
    /// </summary>
    private void InstallShortcuts()
    {
        foreach (WindowShortcut shortcut in WindowShortcuts.All)
        {
            InputBindings.Add(new KeyBinding(
                WindowShortcuts.CommandFor(_model, shortcut.Action),
                shortcut.Key,
                shortcut.Modifiers));
        }
    }

    /// <summary>
    /// Applies the rail toggle's choice: the palette, the app mode, and the saved state right away
    /// so the next launch opens on it. A failed save stays silent through the placement store.
    /// </summary>
    private void ApplyTheme(bool isDark)
    {
        _theme = isDark ? AppTheme.Dark : AppTheme.Light;
        Application.Current.ThemeMode = isDark ? ThemeMode.Dark : ThemeMode.Light;
        ThemePalette.Apply(_theme);
        SavePlacement();
    }

    /// <summary>
    /// Restores the saved normal rectangle clamped onto the virtual screen, and the maximized
    /// state only while that normal rectangle is still wholly on screen. With no readable saved
    /// placement the XAML's centered default stands, and a failed restore never blocks startup.
    /// </summary>
    private void RestorePlacement(WindowPlacement? saved)
    {
        try
        {
            if (saved is null)
                return;

            var screen = new ScreenBounds(
                SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight);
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
        WindowPlacement placement = bounds.IsEmpty
            ? new WindowPlacement(Left, Top, ActualWidth, ActualHeight, maximized)
            : new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, maximized);
        _placement.Save(new SavedWindowState(placement, _theme)
        {
            Activity = new ActivityDockState(_model.Activity.IsExpanded, _model.Activity.Height),
        });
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
        _model.Voice.CancelTranscription();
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
            _model.Activity.PropertyChanged -= OnActivityPropertyChanged;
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
    /// Applies the dock's open state and height to its row: the header and progress track alone
    /// while collapsed, the remembered height clamped into the window's limits while open. The
    /// splitter exists only while the dock can be resized.
    /// </summary>
    private void ApplyDockLayout()
    {
        bool expanded = _model.Activity.IsExpanded;
        double windowHeight = ActualHeight > 0 ? ActualHeight : Height;
        ActivityDockRow.Height = new GridLength(
            expanded
                ? ActivityDockRules.ClampHeight(_model.Activity.Height, windowHeight)
                : ActivityCollapsedHeight);
        ActivitySplitter.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ActivitySplitter.Height = expanded ? 3 : 0;
    }

    /// <summary>
    /// Bounds the chapter list so the Book page never grows to the book's full length: 320px at
    /// the 1140x700 restored floor, and 45% of the window height above it, so a maximized window
    /// shows more rows while a 500-chapter book scrolls inside the list instead of moving the page.
    /// </summary>
    private void ApplyChapterListLayout()
    {
        double windowHeight = ActualHeight > 0 ? ActualHeight : Height;
        double scaled = windowHeight * ChapterListHeightFraction;
        ChapterList.Height = scaled > ChapterListFloorHeight ? scaled : ChapterListFloorHeight;
    }

    /// <summary>
    /// The chapter list's gestures. Ctrl+A includes every chapter. Space flips the focused row
    /// through the gated command. This handler tunnels, so marking the key handled is what stops
    /// the row's check box from toggling a second time.
    /// </summary>
    private void OnChapterListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers == ModifierKeys.Control && e.Key == Key.A)
        {
            if (_model.IncludeAllCommand.CanExecute(null))
                _model.IncludeAllCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.KeyboardDevice.Modifiers != ModifierKeys.None || e.Key != Key.Space)
            return;
        if (FocusedChapterRow() is not { } row)
            return;
        if (!_model.ToggleChapterInclusionCommand.CanExecute(row))
            return;
        _model.ToggleChapterInclusionCommand.Execute(row);
        e.Handled = true;
    }

    /// <summary>
    /// The row under the keyboard cursor, read from the focused element's list item because the
    /// keyboard focus sits on the row's check box. The list's own selection answers when no item
    /// holds focus, which is the case after a click on the empty space under the rows.
    /// </summary>
    private ChapterRowViewModel? FocusedChapterRow()
    {
        DependencyObject? node = Keyboard.FocusedElement as DependencyObject;
        while (node is not null and not ListBoxItem)
            node = VisualTreeHelper.GetParent(node);
        return node is ListBoxItem { DataContext: ChapterRowViewModel row }
            ? row
            : ChapterList.SelectedItem as ChapterRowViewModel;
    }

    /// <summary>
    /// The dock's state drives the window: the open state and height re-lay the row and persist,
    /// new rows follow the bottom while following, and a stage change is announced once. A
    /// failure that expands the dock suppresses the one follow scroll that follows it, so the
    /// viewport stays where the reader left it.
    /// </summary>
    private void OnActivityPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ActivityDockViewModel.IsExpanded):
                ApplyDockLayout();
                SavePlacement();
                _suppressFollowScroll = _model.Activity.IsExpanded;
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => _suppressFollowScroll = false));
                break;
            case nameof(ActivityDockViewModel.Height):
                ApplyDockLayout();
                SavePlacement();
                break;
            case nameof(ActivityDockViewModel.Lines):
                if (!_suppressFollowScroll && _model.Activity.IsFollowing)
                    FollowLatest();
                break;
            case nameof(ActivityDockViewModel.IsFollowing):
            case nameof(ActivityDockViewModel.ShowJumpToLatest):
                if (_model.Activity.IsFollowing)
                    FollowLatest();
                break;
            case nameof(ActivityDockViewModel.HasReceipt):
                CaptureSmokeVisualProof();
                break;
            case nameof(ActivityDockViewModel.StateText):
                AnnounceActivityState();
                break;
        }
    }

    /// <summary>
    /// Scrolls the newest row into view once the list has taken the rebuilt items, marking the
    /// move as the dock's own so it never reads as a user scroll that pauses follow.
    /// </summary>
    private void FollowLatest()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (ActivityList.Items.Count == 0)
                return;
            _scrollingToLatest = true;
            try
            {
                ActivityList.ScrollIntoView(ActivityList.Items[^1]);
            }
            finally
            {
                _scrollingToLatest = false;
            }
        }));
    }

    /// <summary>
    /// Renders the smoke's visual proof when the completion receipt lands: the dock and the
    /// receipt beside the run JSON. Only a smoke run resolves a run directory, so production
    /// never writes these files. A failed render is logged, never fatal, because the JSON
    /// evidence stays the record either way.
    /// </summary>
    private void CaptureSmokeVisualProof()
    {
        Dispatcher.BeginInvoke(
            DispatcherPriority.Render,
            new Action(() =>
            {
                if (!_model.Activity.HasReceipt)
                    return;
                string? runDirectory = SmokeVisualProof.TryResolveRunDirectory(_workflow.DataRoot);
                if (runDirectory is null)
                    return;
                try
                {
                    UpdateLayout();
                    SmokeVisualProof.Capture(ActivityDock, ActivityReceipt, runDirectory);
                }
                catch (Exception failure)
                {
                    Serilog.Log.ForContext<MainWindow>().Warning(failure, "Smoke visual proof capture failed.");
                }
            }));
    }

    /// <summary>
    /// The dock owns its own scroll: a user's upward move pauses follow, while the extent growth
    /// an appended row causes is the dock's own layout and never a user move.
    /// </summary>
    private void OnActivityListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_scrollingToLatest || e.ExtentHeightChange != 0)
            return;
        if (e.VerticalChange < 0)
            _model.Activity.PauseFollow();
    }

    /// <summary>
    /// The dock body scrolls itself. PageUp and PageDown move one viewport, Home and End move to
    /// either edge, and none of them moves the selection, which the list's own keys would do. A
    /// focused row message keeps these keys for its text, because selecting text is why it is
    /// focusable.
    /// </summary>
    private void OnActivityListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase)
            return;
        ScrollViewer? viewer = FindDescendantScrollViewer(ActivityList);
        if (viewer is null)
            return;
        switch (e.Key)
        {
            case Key.PageUp:
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset - viewer.ViewportHeight);
                break;
            case Key.PageDown:
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + viewer.ViewportHeight);
                break;
            case Key.Home:
                viewer.ScrollToTop();
                break;
            case Key.End:
                viewer.ScrollToEnd();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// The list's own scroll viewer. The scroll chrome lives in the template, so the walk starts
    /// at the list and stops at the first viewer, which is the one wrapping the items.
    /// </summary>
    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is ScrollViewer viewer)
                return viewer;
            if (FindDescendantScrollViewer(child) is { } nested)
                return nested;
        }
        return null;
    }

    /// <summary>
    /// The splitter's new height is read back after the drag and clamped, so a saved height is
    /// always one the window can show again.
    /// </summary>
    private void OnActivitySplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _model.Activity.Height = ActivityDockRules.ClampHeight(ActivityDockRow.ActualHeight, ActualHeight);
        ApplyDockLayout();
        SavePlacement();
    }

    /// <summary>
    /// Copies the selected rows as timestamped lines, or the visible log when nothing stands
    /// selected, so Ctrl+C works whether the reader selected rows or no row at all.
    /// </summary>
    private void OnActivityCopy(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        string text = SelectedActivityText();
        if (text.Length > 0)
            Clipboard.SetText(text);
    }

    private void OnActivityCopyCanExecute(object sender, CanExecuteRoutedEventArgs e) =>
        e.CanExecute = true;

    private string SelectedActivityText() =>
        _model.Activity.SelectedCopyText(ActivityList.SelectedItems.OfType<ActivityLineViewModel>());

    /// <summary>
    /// Announces the header's live state once per stage change: the text becomes the region's
    /// name, then the region raises the live-region event. Percent ticks never announce, and a
    /// settled run clears the name with the visible text so the element never keeps a stage the
    /// dock has already left behind.
    /// </summary>
    private void AnnounceActivityState()
    {
        string text = _model.Activity.StateText;
        AutomationProperties.SetName(ActivityState, text);
        if (text.Length == 0)
            return;
        AutomationPeer? peer = UIElementAutomationPeer.FromElement(ActivityState)
            ?? UIElementAutomationPeer.CreatePeerForElement(ActivityState);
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

    /// <summary>
    /// The shell's classic file-drop message, carrying the same payload an OLE drop does: the
    /// dropped paths are read into strings, the shell's block is released, and the request runs
    /// through the one import entry. The message is handled here so the window procedure never
    /// sees a payload it would forward to a default handler this window does not have.
    /// </summary>
    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WM_DROPFILES)
            return IntPtr.Zero;
        handled = true;
        try
        {
            uint count = DragQueryFileW(wParam, 0xFFFFFFFF, null, 0);
            var paths = new List<string>((int)count);
            for (uint index = 0; index < count; index++)
            {
                uint length = DragQueryFileW(wParam, index, null, 0);
                if (length == 0)
                    continue;
                var buffer = new StringBuilder((int)length + 1);
                if (DragQueryFileW(wParam, index, buffer, (uint)buffer.Capacity) == 0)
                    continue;
                paths.Add(buffer.ToString());
            }
            if (paths.Count > 0)
                _ = _model.DropAsync(paths);
        }
        finally
        {
            // A shell-sent message carries a block the receiver releases with DragFinish. A sender
            // that allocated the block in this process's own address space marks the unused lParam
            // and releases it itself: DragFinish on that pointer frees memory this process never
            // allocated, which corrupts the heap. The marker is what keeps the two apart.
            if (lParam != HarnessBlock)
                DragFinish(wParam);
        }
        return IntPtr.Zero;
    }

    private const int WM_DROPFILES = 0x0233;
    private static readonly IntPtr HarnessBlock = 0x53544F4E;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint fileIndex, StringBuilder? fileName, uint cch);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);

    /// <summary>Selection is the view's, so the view requeries the parameter-driven command gates.</summary>
    private void OnReviewListSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        CommandManager.InvalidateRequerySuggested();

    /// <summary>
    /// The review page owns the one scrollbar. The list measures all of its rows, so a wheel over
    /// any row is raised again on the page's own scroller; the list itself never consumes it, and
    /// the new event starts on the scroller so this preview handler cannot run a second time.
    /// </summary>
    private void OnReviewListPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled)
            return;
        e.Handled = true;
        ReviewScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        });
    }

    /// <summary>
    /// The carry-over page owns the one scrollbar, for the same reason as the review page: the
    /// list measures every row, so a wheel over any row is raised again on the page's scroller.
    /// </summary>
    private void OnCarryOverListPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled)
            return;
        e.Handled = true;
        CarryOverScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        });
    }

    /// <summary>
    /// A Voice transcript commits when it loses focus. The box holds the row snapshot text, so
    /// the commit reads the edit the user left behind and hands it to the Voice command.
    /// </summary>
    private void OnVoiceTranscriptCommit(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box && box.DataContext is ViewModels.VoiceClipRowViewModel row)
            _model.Voice.CommitVoiceTranscriptCommand.Execute(new ViewModels.VoiceTranscriptEdit(row.Index, box.Text));
    }

    /// <summary>
    /// Enter commits the same transcript as lost focus, so a keyboard user does not have to leave
    /// the field before the edit reaches the review state.
    /// </summary>
    private void OnVoiceTranscriptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        OnVoiceTranscriptCommit(sender, e);
        e.Handled = true;
    }

    /// <summary>
    /// A Settings field commits when it loses focus. The text binding updates the view model on each
    /// keystroke, so the commit here reads the edit the user left behind.
    /// </summary>
    private void OnSettingsFieldCommit(object sender, RoutedEventArgs e) => _model.Settings.Commit();

    /// <summary>
    /// Runs the slice-2 zero-gap chain over the preview recording in place: the raw temporary
    /// is replaced by the chained file, so the audition's tracked path stays the only file and
    /// stopping still deletes it. An empty chain plays the recording untouched.
    /// </summary>
    private static string RunPreviewChain(FfmpegTools ffmpeg, string source, string chain)
    {
        if (chain.Length == 0)
            return source;
        string chainedPath = source + ".preview.opus";
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            ffmpeg.FfmpegPath,
            [
                "-hide_banner",
                "-nostdin",
                "-v", "error",
                "-y",
                "-i", Path.GetFullPath(source),
                "-af", chain,
                "-map", "0:a",
                "-map_metadata", "-1",
                "-c:a", "libopus",
                "-b:a", "48000",
                "-vbr", "on",
                "-ac", "1",
                "-application", "audio",
                "-f", "ogg",
                chainedPath,
            ],
            Path.GetDirectoryName(source)!,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        if (result.ExitCode != 0)
            throw new OpusEncodingException(
                ToolErrorText.Append($"FFmpeg could not process the preview: exit {result.ExitCode}", result.StandardError));
        File.Delete(source);
        File.Move(chainedPath, source);
        return source;
    }

    /// <summary>
    /// Enter commits the same document as lost focus, so a keyboard user does not have to leave the
    /// field before the edit reaches the file.
    /// </summary>
    private void OnSettingsFieldKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        _model.Settings.Commit();
        e.Handled = true;
    }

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

    private string? PickVoiceAudioPath()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose chapter audio",
            Filter = VoiceViewModel.AudioFileFilter,
            InitialDirectory = Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>
    /// Picks voice packages to import. Multiple selection is enabled, and the picker opens in the
    /// local-voices folder when it exists, because that is where exported packages land; otherwise
    /// it starts in the directory the app was launched from, like the other pickers.
    /// </summary>
    private string[]? PickVoiceImportPath()
    {
        string localVoices = Path.Combine(Environment.CurrentDirectory, "local-voices");
        var dialog = new OpenFileDialog
        {
            Title = "Import voice",
            Filter = StoneText.App.Voice.VoiceFileExchange.FileFilter,
            Multiselect = true,
            InitialDirectory = Directory.Exists(localVoices) ? localVoices : Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : null;
    }

    private string? PickVoiceExportPath()
    {
        // The default name follows the most recently saved voice, falling back to the
        // extension-bearing placeholder when nothing has saved yet.
        string name = _model.Voice.SavedVoiceName.Trim();
        var dialog = new SaveFileDialog
        {
            Title = "Export voice",
            FileName = name.Length > 0 ? name + StoneText.App.Voice.VoiceFileExchange.FileExtension : "voice" + StoneText.App.Voice.VoiceFileExchange.FileExtension,
            DefaultExt = StoneText.App.Voice.VoiceFileExchange.FileExtension,
            Filter = StoneText.App.Voice.VoiceFileExchange.FileFilter,
            InitialDirectory = Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>
    /// Picks one exported book metadata document. The picker opens in the retained books folder
    /// when it exists, because that is where both exported copies of a document live; otherwise
    /// it starts in the directory the app was launched from, like the EPUB picker.
    /// </summary>
    private string? PickCarryOverPath()
    {
        // The shell resolves its start folder with a Win32 parser that refuses forward slashes,
        // and the data root may carry them (a config may spell the path either way), so the
        // picker is handed the normalized path instead of the configured spelling.
        string booksParent = Path.GetFullPath(BookOutput.BooksParent(_workflow.DataRoot));
        var dialog = new OpenFileDialog
        {
            Title = "Carry over cast",
            Filter = "Book metadata (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(booksParent) ? booksParent : Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? PickConfigImportPath()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import configuration",
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? PickConfigExportPath()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export configuration",
            FileName = "stonetext-config.json",
            DefaultExt = ".json",
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
