using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using StoneText.App.Activity;
using ActivityKind = StoneText.App.Activity.ActivityKind;

namespace StoneText.App.ViewModels;

/// <summary>
/// One rendered activity row: the entry's own timestamp, message, optional detail, and kind.
/// The badge carries the problem word the row's style keys on: Error, Warning, or empty.
/// </summary>
internal sealed class ActivityRowViewModel(ActivityEntry entry) : INotifyPropertyChanged
{
    private ActivityEntry _entry = entry;

    /// <summary>The entry's own timestamp, rendered on the log's own clock.</summary>
    public string TimeText => _entry.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The one user-facing fact, with the problem kind named where one applies.</summary>
    public string Message => _entry.Kind switch
    {
        ActivityKind.Warning => $"Warning: {_entry.Text}",
        ActivityKind.Error => $"Error: {_entry.Text}",
        _ => _entry.Text,
    };

    /// <summary>The optional second line, or null when the fact fits one row.</summary>
    public string? Detail => _entry.Detail;

    /// <summary>The severity, which decides the row's style.</summary>
    public ActivityKind Kind => _entry.Kind;

    /// <summary>True for the kinds the Problems filter keeps.</summary>
    public bool IsProblem => _entry.Kind is ActivityKind.Warning or ActivityKind.Error;

    /// <summary>Error, Warning, or empty, naming the problem word for the row's style.</summary>
    public string Badge => IsProblem ? Kind.ToString() : "";

    internal bool IsProgress => _entry.Kind == ActivityKind.Progress;

    /// <summary>
    /// Restates a progress row's stage text without rebuilding the dock's group and line views.
    /// </summary>
    internal void UpdateProgressText(string text)
    {
        if (_entry.Text == text)
            return;
        _entry = _entry with { Text = text };
        Raise(nameof(Message));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
/// <summary>
/// One rendered activity group: a run's title and start with its rows, or a divider naming the
/// book that follows. A divider carries no rows because it separates, not because it happened.
/// </summary>
internal sealed class ActivityGroupViewModel(ActivityGroup group)
{
    /// <summary>The run title, or the new book's name on a divider.</summary>
    public string Title => group.Title;

    /// <summary>The run's own start, or null on a divider which names no run.</summary>
    public string? StartedText => group.Started?.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>True for a new-book separator.</summary>
    public bool IsDivider => group.IsDivider;

    /// <summary>The log run this group renders, or null on a divider.</summary>
    internal ActivityRun? Run => group.Run;

    /// <summary>The group's rows in log order.</summary>
    public ObservableCollection<ActivityRowViewModel> Rows { get; } =
        new(group.Entries.Select(entry => new ActivityRowViewModel(entry)));
}

/// <summary>What one flat dock line is: a new-book divider, a run boundary, or one fact.</summary>
internal enum ActivityLineKind
{
    Divider,
    Header,
    Entry,
}

/// <summary>
/// One flat row of the dock's list: a divider naming the next book, a run header carrying the
/// run's title and start, or one entry. The list binds one item type, so these are the three
/// shapes of the same line.
/// </summary>
internal sealed class ActivityLineViewModel : INotifyPropertyChanged
{
    private ActivityLineViewModel(
        ActivityLineKind kind,
        string title,
        string? startedText,
        ActivityRowViewModel? row)
    {
        Kind = kind;
        Title = title;
        StartedText = startedText;
        Row = row;
        if (row is not null)
            row.PropertyChanged += OnRowChanged;
    }

    /// <summary>Which of the three shapes this line is.</summary>
    public ActivityLineKind Kind { get; }

    /// <summary>The run title, or the new book's name on a divider.</summary>
    public string Title { get; }

    /// <summary>The run's own start, or null on a divider.</summary>
    public string? StartedText { get; }

    /// <summary>The entry this line renders, or null on a header and a divider.</summary>
    public ActivityRowViewModel? Row { get; }

    /// <summary>True for a new-book separator.</summary>
    public bool IsDivider => Kind == ActivityLineKind.Divider;

    /// <summary>True for a run boundary.</summary>
    public bool IsHeader => Kind == ActivityLineKind.Header;

    /// <summary>True for one fact.</summary>
    public bool IsEntry => Kind == ActivityLineKind.Entry;

    /// <summary>The divider's one line, naming the book that follows.</summary>
    public string DividerText => $"-- {Title} --";

    /// <summary>The entry's own timestamp, empty on a header and a divider.</summary>
    public string TimeText => Row?.TimeText ?? "";

    /// <summary>The one user-facing fact, empty on a header and a divider.</summary>
    public string Message => Row?.Message ?? "";

    /// <summary>The optional second line, or null when the fact fits one row.</summary>
    public string? Detail => Row?.Detail;

    /// <summary>True for an error entry, which paints the error ground and left rule.</summary>
    public bool IsError => Row?.Kind == ActivityKind.Error;

    /// <summary>True for a warning entry, which paints only a quiet left rule.</summary>
    public bool IsWarning => Row?.Kind == ActivityKind.Warning;

    internal static ActivityLineViewModel ForDivider(ActivityGroupViewModel group) =>
        new(ActivityLineKind.Divider, group.Title, null, null);

    internal static ActivityLineViewModel ForHeader(ActivityGroupViewModel group) =>
        new(ActivityLineKind.Header, group.Title, group.StartedText, null);

    internal static ActivityLineViewModel ForEntry(ActivityRowViewModel row) =>
        new(ActivityLineKind.Entry, "", null, row);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActivityRowViewModel.Message))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Message)));
    }
}

/// <summary>
/// The Activity dock the shell binds: the log-owned run groups and their flat row list rebuilt
/// on every mutation, the Problems filter with its copy, the expanded state and height, the
/// follow state with its jump command, the live header state the shell sets with the elapsed
/// clock and worker load gauge beside it, the current run's truthful percentage, the log folder
/// target, the completion receipt that names the resolved output folder, and the single
/// error-row failure entry. Every mutation runs through the injected marshal context under one
/// gate, so worker threads never touch the bound collections half-written.
/// </summary>
internal sealed class ActivityDockViewModel : System.ComponentModel.INotifyPropertyChanged, IActivitySink
{
    /// <summary>The expanded height the dock opens with and restores.</summary>
    public const double DefaultHeight = 200;

    private readonly Action<Action> _marshal;
    private readonly ActivityLog _log;
    private readonly string _dataRoot;
    private readonly Func<string, bool> _openFolder;
    private readonly Action<string> _copyToClipboard;
    private readonly object _gate = new();
    private ActivityRun? _currentRun;
    private bool _problemsOnly = true;
    private bool _isExpanded = true;
    private double _height = DefaultHeight;
    private bool _isFollowing = true;
    private string _stateText = "";
    private string _elapsedText = "";
    private string _workerLoadText = "";
    private string _receiptFolderPath = "";

    /// <summary>
    /// <paramref name="marshal"/> serializes every mutation onto the owning context.
    /// <paramref name="clock"/> is the log's own clock; tests script it, the app reads the wall
    /// clock. <paramref name="openFolder"/> opens the log folder; tests script it, the app
    /// shells out. <paramref name="copyToClipboard"/> receives the copy text; the app writes
    /// the clipboard, tests capture the string.
    /// </summary>
    public ActivityDockViewModel(
        Action<Action> marshal,
        string dataRoot,
        Func<DateTimeOffset>? clock = null,
        Func<string, bool>? openFolder = null,
        Action<string>? copyToClipboard = null)
    {
        ArgumentNullException.ThrowIfNull(marshal);
        ArgumentNullException.ThrowIfNull(dataRoot);
        _marshal = marshal;
        _dataRoot = dataRoot;
        _log = new ActivityLog(clock ?? (() => DateTimeOffset.Now));
        _openFolder = openFolder ?? OpenInExplorer;
        _copyToClipboard = copyToClipboard ?? (text => Clipboard.SetText(text));
        ToggleProblemsCommand = new RelayCommand(() => ProblemsOnly = !ProblemsOnly);
        ToggleExpandedCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        JumpToLatestCommand = new RelayCommand(ResumeFollow);
        CopyCommand = new RelayCommand(() => _copyToClipboard(CopyText()));
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        OpenReceiptFolderCommand = new RelayCommand(OpenReceiptFolder);
        CopyReceiptPathCommand = new RelayCommand(CopyReceiptPath);
    }

    /// <inheritdoc />
    public ActivityRun? CurrentRun => _currentRun;

    /// <summary>True when any group exists, divider or run.</summary>
    public bool HasGroups => _log.Groups().Count > 0;

    /// <summary>The groups the view binds, rebuilt from the log on every mutation.</summary>
    public ObservableCollection<ActivityGroupViewModel> Groups { get; } = [];

    /// <summary>
    /// The groups flattened into the list's rows: a divider, then each run's header and its
    /// entries. Rebuilt beside <see cref="Groups"/> on every mutation and on a filter change.
    /// </summary>
    public ObservableCollection<ActivityLineViewModel> Lines { get; } = [];

    /// <summary>True trims the groups to warning and error rows with their boundaries; on by default.</summary>
    public bool ProblemsOnly
    {
        get => _problemsOnly;
        set
        {
            if (_problemsOnly == value)
                return;
            _problemsOnly = value;
            Rebuild();
            Raise(nameof(ProblemsOnly));
        }
    }

    /// <summary>Flips the Problems filter.</summary>
    public ICommand ToggleProblemsCommand { get; }

    /// <summary>The timestamped copy text for the visible filter.</summary>
    public string CopyText() => _log.CopyText(_problemsOnly);

    /// <summary>
    /// The selected rows as copy text: one timestamped line per selected entry row, with its
    /// detail on an indented line below it, in the selection's own order. A selection holding no
    /// entry row copies the visible log instead, so Ctrl+C still yields text when only a run
    /// header or a divider stands selected.
    /// </summary>
    public string SelectedCopyText(IEnumerable<ActivityLineViewModel>? selection)
    {
        var lines = new List<string>();
        foreach (ActivityLineViewModel line in selection ?? [])
        {
            if (!line.IsEntry)
                continue;
            lines.Add($"{line.TimeText}  {line.Message}");
            if (!string.IsNullOrEmpty(line.Detail))
                lines.Add($"    {line.Detail}");
        }
        return lines.Count > 0 ? string.Join('\n', lines) : CopyText();
    }

    /// <summary>Copies the visible text through the injected receiver.</summary>
    public ICommand CopyCommand { get; }

    /// <summary>True while the dock shows its rows; false collapses it to its header.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;
            _isExpanded = value;
            Raise(nameof(IsExpanded));
        }
    }

    /// <summary>Flips the collapsed state.</summary>
    public ICommand ToggleExpandedCommand { get; }

    /// <summary>The dock's expanded height; the view clamps it against its window.</summary>
    public double Height
    {
        get => _height;
        set
        {
            double next = double.IsFinite(value)
                ? Math.Max(value, StoneText.App.Persistence.ActivityDockRules.MinimumHeight)
                : DefaultHeight;
            if (_height == next)
                return;
            _height = next;
            Raise(nameof(Height));
        }
    }

    /// <summary>True while new rows scroll into view on their own.</summary>
    public bool IsFollowing
    {
        get => _isFollowing;
        private set
        {
            if (_isFollowing == value)
                return;
            _isFollowing = value;
            Raise(nameof(IsFollowing));
            Raise(nameof(ShowJumpToLatest));
        }
    }

    /// <summary>True once the user scrolled up, which offers the jump back to the newest row.</summary>
    public bool ShowJumpToLatest => !IsFollowing;

    /// <summary>The user scrolled up: new rows arrive without moving the viewport.</summary>
    public void PauseFollow() => IsFollowing = false;

    /// <summary>New rows scroll into view on their own again.</summary>
    public void ResumeFollow() => IsFollowing = true;

    /// <summary>Returns to the newest row and follows again.</summary>
    public ICommand JumpToLatestCommand { get; }

    /// <summary>The live header state the shell composes; empty when nothing runs.</summary>
    public string StateText
    {
        get => _stateText;
        set
        {
            if (_stateText == value)
                return;
            _stateText = value;
            Raise(nameof(StateText));
        }
    }

    /// <summary>
    /// The elapsed clock segment beside the live state; it carries its own leading separator and
    /// is empty when no analysis runs.
    /// </summary>
    public string ElapsedText
    {
        get => _elapsedText;
        set
        {
            if (_elapsedText == value)
                return;
            _elapsedText = value;
            Raise(nameof(ElapsedText));
            Raise(nameof(HasElapsed));
        }
    }

    /// <summary>True while the header shows the elapsed clock.</summary>
    public bool HasElapsed => ElapsedText.Length > 0;

    /// <summary>
    /// The worker load gauge beside the live state: private memory and CPU as a percent of one
    /// core, with its own leading separator. It is a gauge, never an Activity row and never
    /// announced through the live region.
    /// </summary>
    public string WorkerLoadText
    {
        get => _workerLoadText;
        set
        {
            if (_workerLoadText == value)
                return;
            _workerLoadText = value;
            Raise(nameof(WorkerLoadText));
            Raise(nameof(HasWorkerLoad));
        }
    }

    /// <summary>True while the header shows the worker load gauge.</summary>
    public bool HasWorkerLoad => WorkerLoadText.Length > 0;

    /// <summary>The current run's percentage, or null when no run reports one.</summary>
    public int? ProgressPercent => _currentRun?.Percent;

    /// <summary>True while the current run reports a percentage.</summary>
    public bool HasProgress => ProgressPercent is not null;

    /// <summary>The log folder the Open command targets; the folder lives under the data root.</summary>
    public string LogFolderPath => Path.Combine(_dataRoot, "logs");

    /// <summary>Opens the log folder without reading the log itself.</summary>
    public ICommand OpenLogFolderCommand { get; }

    /// <summary>
    /// The resolved output folder the completion receipt names, exactly as the workflow resolved
    /// it. Empty when no receipt shows; the dock never composes this path.
    /// </summary>
    public string ReceiptFolderPath => _receiptFolderPath;

    /// <summary>True while the completion receipt shows its folder and its two affordances.</summary>
    public bool HasReceipt => _receiptFolderPath.Length > 0;

    /// <summary>Opens the receipt's output folder; a failed open notes one App error row.</summary>
    public ICommand OpenReceiptFolderCommand { get; }

    /// <summary>Copies the receipt's raw output folder path.</summary>
    public ICommand CopyReceiptPathCommand { get; }

    /// <summary>
    /// Shows the completion receipt for the resolved output folder. A repeated sync of the same
    /// folder is silent, and the receipt stays until the next conversion run begins.
    /// </summary>
    public void ShowReceipt(string folderPath)
    {
        ArgumentNullException.ThrowIfNull(folderPath);
        Mutate(() => SetReceipt(folderPath));
    }

    /// <inheritdoc />
    public void BeginRun(ActivityScope scope, string title)
    {
        Mutate(() =>
        {
            if (scope == ActivityScope.Conversion)
                ClearReceipt();
            _currentRun = _log.BeginRun(scope, title);
            Rebuild();
        });
    }

    /// <inheritdoc />
    public void Note(ActivityKind kind, ActivityScope scope, string text, string? detail = null)
    {
        Mutate(() =>
        {
            if (_currentRun is null)
                _currentRun = _log.BeginRun(ActivityScope.App, "App");
            _log.Note(kind, scope, text, detail);
            Rebuild();
        });
    }

    /// <inheritdoc />
    public void SetProgress(int percent, string stage)
    {
        Mutate(() =>
        {
            if (_currentRun is null)
                _currentRun = _log.BeginRun(ActivityScope.App, "App");
            if (_log.SetProgress(_currentRun, percent, stage))
            {
                Rebuild();
                return;
            }
            if (!_problemsOnly)
                UpdateProgressRow(_currentRun, stage);
            Raise(nameof(ProgressPercent));
            Raise(nameof(HasProgress));
        });
    }

    /// <inheritdoc />
    public void EndRun(ActivityKind state, string text)
    {
        Mutate(() =>
        {
            if (_currentRun is { } run)
            {
                _log.EndRun(run, state, text);
                _currentRun = null;
            }
            Rebuild();
        });
    }

    /// <inheritdoc />
    public void Divider(string title)
    {
        Mutate(() =>
        {
            _log.Divider(title);
            _currentRun = null;
            Rebuild();
        });
    }

    /// <summary>
    /// Appends exactly one error row for the failure. A failure while collapsed expands the
    /// dock; the follow state is untouched, so the viewport never moves.
    /// </summary>
    public void NoteFailure(ActivityScope scope, string message)
    {
        Mutate(() =>
        {
            if (_currentRun is null)
                _currentRun = _log.BeginRun(ActivityScope.App, "App");
            _log.Note(ActivityKind.Error, scope, message);
            if (!IsExpanded)
                IsExpanded = true;
            Rebuild();
        });
    }

    /// <summary>Copies the visible timestamped text through the injected receiver.</summary>
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(LogFolderPath);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            NoteFailure(ActivityScope.App, "The log folder could not be opened.");
            return;
        }
        bool opened;
        try
        {
            opened = _openFolder(LogFolderPath);
        }
        catch (Exception)
        {
            opened = false;
        }
        if (!opened)
            NoteFailure(ActivityScope.App, "The log folder could not be opened.");
    }

    private void SetReceipt(string folderPath)
    {
        if (folderPath.Length == 0 || _receiptFolderPath == folderPath)
            return;
        _receiptFolderPath = folderPath;
        Raise(nameof(ReceiptFolderPath));
        Raise(nameof(HasReceipt));
    }

    private void ClearReceipt()
    {
        if (_receiptFolderPath.Length == 0)
            return;
        _receiptFolderPath = "";
        Raise(nameof(ReceiptFolderPath));
        Raise(nameof(HasReceipt));
    }

    private void OpenReceiptFolder()
    {
        string folder = ReceiptFolderPath;
        if (folder.Length == 0)
            return;
        bool opened;
        try
        {
            opened = _openFolder(folder);
        }
        catch (Exception)
        {
            opened = false;
        }
        if (!opened)
            NoteFailure(ActivityScope.App, "The output folder could not be opened.");
    }

    private void CopyReceiptPath()
    {
        string folder = ReceiptFolderPath;
        if (folder.Length > 0)
            _copyToClipboard(folder);
    }

    /// <summary>
    /// Runs one mutation on the marshal context under the one gate, so a log write and the
    /// collections rebuilt from it never interleave. A production marshal already serializes on
    /// the dispatcher; the gate keeps an inline marshal correct when two producers report at once.
    /// </summary>
    private void Mutate(Action mutation) => _marshal(() =>
    {
        lock (_gate)
            mutation();
    });

    /// <summary>
    /// Restates the one visible progress row of the current run; a full rebuild is the fallback
    /// only when the rendered views no longer hold that row.
    /// </summary>
    private void UpdateProgressRow(ActivityRun run, string stage)
    {
        for (int index = Groups.Count - 1; index >= 0; index--)
        {
            ActivityGroupViewModel group = Groups[index];
            if (group.Run != run)
                continue;
            ActivityRowViewModel? row = group.Rows.LastOrDefault(candidate => candidate.IsProgress);
            if (row is not null)
            {
                row.UpdateProgressText(stage);
                return;
            }
            break;
        }
        Rebuild();
    }

    private void Rebuild()
    {
        List<ActivityGroupViewModel> views = [];
        List<ActivityLineViewModel> lines = [];
        foreach (ActivityGroup group in _log.Groups(_problemsOnly))
        {
            var view = new ActivityGroupViewModel(group);
            views.Add(view);
            if (view.IsDivider)
            {
                lines.Add(ActivityLineViewModel.ForDivider(view));
                continue;
            }
            lines.Add(ActivityLineViewModel.ForHeader(view));
            foreach (ActivityRowViewModel row in view.Rows)
                lines.Add(ActivityLineViewModel.ForEntry(row));
        }
        Groups.Clear();
        foreach (ActivityGroupViewModel view in views)
            Groups.Add(view);
        Lines.Clear();
        foreach (ActivityLineViewModel line in lines)
            Lines.Add(line);
        Raise(nameof(Lines));
        Raise(nameof(ProgressPercent));
        Raise(nameof(HasProgress));
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));

    private static bool OpenInExplorer(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return true;
    }
}
