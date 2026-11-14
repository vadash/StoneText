using System.Collections.ObjectModel;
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
internal sealed class ActivityRowViewModel(ActivityEntry entry)
{
    /// <summary>The entry's own timestamp, rendered on the log's own clock.</summary>
    public string TimeText => entry.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The one user-facing fact, with the problem kind named where one applies.</summary>
    public string Message => entry.Kind switch
    {
        ActivityKind.Warning => $"Warning: {entry.Text}",
        ActivityKind.Error => $"Error: {entry.Text}",
        _ => entry.Text,
    };

    /// <summary>The optional second line, or null when the fact fits one row.</summary>
    public string? Detail => entry.Detail;

    /// <summary>The severity, which decides the row's style.</summary>
    public ActivityKind Kind => entry.Kind;

    /// <summary>True for the kinds the Problems filter keeps.</summary>
    public bool IsProblem => entry.Kind is ActivityKind.Warning or ActivityKind.Error;

    /// <summary>Error, Warning, or empty, naming the problem word for the row's style.</summary>
    public string Badge => IsProblem ? Kind.ToString() : "";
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

    /// <summary>The group's rows in log order.</summary>
    public ObservableCollection<ActivityRowViewModel> Rows { get; } =
        new(group.Entries.Select(entry => new ActivityRowViewModel(entry)));
}

/// <summary>
/// The Activity dock the shell binds: the log-owned run groups rebuilt on every mutation, the
/// Problems filter with its copy, the expanded state and height, the follow state with its jump
/// command, the live header state the shell sets, the current run's truthful percentage, the log
/// folder target, and the single error-row failure entry. Every mutation runs through the
/// injected marshal context, so worker threads never touch the bound collections.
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
    private ActivityRun? _currentRun;
    private bool _problemsOnly;
    private bool _isExpanded = true;
    private double _height = DefaultHeight;
    private bool _isFollowing = true;
    private string _stateText = "";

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
    }

    /// <inheritdoc />
    public ActivityRun? CurrentRun => _currentRun;

    /// <summary>True when any group exists, divider or run.</summary>
    public bool HasGroups => _log.Groups().Count > 0;

    /// <summary>The groups the view binds, rebuilt from the log on every mutation.</summary>
    public ObservableCollection<ActivityGroupViewModel> Groups { get; } = [];

    /// <summary>True trims the groups to warning and error rows with their boundaries.</summary>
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

    /// <summary>The current run's percentage, or null when no run reports one.</summary>
    public int? ProgressPercent => _currentRun?.Percent;

    /// <summary>True while the current run reports a percentage.</summary>
    public bool HasProgress => ProgressPercent is not null;

    /// <summary>The log folder the Open command targets; the folder lives under the data root.</summary>
    public string LogFolderPath => Path.Combine(_dataRoot, "logs");

    /// <summary>Opens the log folder without reading the log itself.</summary>
    public ICommand OpenLogFolderCommand { get; }

    /// <inheritdoc />
    public void BeginRun(ActivityScope scope, string title)
    {
        _marshal(() =>
        {
            _currentRun = _log.BeginRun(scope, title);
            Rebuild();
        });
    }

    /// <inheritdoc />
    public void Note(ActivityKind kind, ActivityScope scope, string text, string? detail = null)
    {
        _marshal(() =>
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
        _marshal(() =>
        {
            if (_currentRun is null)
                _currentRun = _log.BeginRun(ActivityScope.App, "App");
            _log.SetProgress(_currentRun, percent, stage);
            Rebuild();
        });
    }

    /// <inheritdoc />
    public void EndRun(ActivityKind state, string text)
    {
        _marshal(() =>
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
        _marshal(() =>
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
        _marshal(() =>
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

    private void Rebuild()
    {
        Groups.Clear();
        foreach (ActivityGroup group in _log.Groups(_problemsOnly))
            Groups.Add(new ActivityGroupViewModel(group));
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
