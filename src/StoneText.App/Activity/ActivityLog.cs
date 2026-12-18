using System.Globalization;
using System.Text;

namespace StoneText.App.Activity;

/// <summary>
/// The severity of one activity row. <see cref="Warning"/> and <see cref="Error"/> are the problem
/// kinds the dock's Problems filter keeps.
/// </summary>
internal enum ActivityKind
{
    Note,
    Progress,
    Warning,
    Error,
}

/// <summary>
/// The workflow area an activity row came from. The scope never narrows a row: it only labels it.
/// </summary>
internal enum ActivityScope
{
    Book,
    Review,
    CarryOver,
    Casting,
    Conversion,
    Voice,
    App,
}

/// <summary>
/// One user-facing fact. <see cref="Text"/> is one sentence and never carries an id, a service
/// name, or a stack trace; <see cref="Detail"/> holds the optional second line.
/// </summary>
internal sealed record ActivityEntry(
    DateTimeOffset At,
    ActivityKind Kind,
    ActivityScope Scope,
    string Text,
    string? Detail);

/// <summary>
/// One group of activity rows sharing a start. The run is the unit the dock shows as a group, so a
/// progress update replaces the one progress row in place instead of appending a row per tick.
/// </summary>
internal sealed class ActivityRun
{
    private readonly List<ActivityEntry> _entries = [];
    private int _progressIndex = -1;

    internal ActivityRun(string id, ActivityScope scope, string title, DateTimeOffset started)
    {
        Id = id;
        Scope = scope;
        Title = title;
        Started = started;
    }

    public string Id { get; }

    public ActivityScope Scope { get; }

    public string Title { get; }

    public DateTimeOffset Started { get; }

    public DateTimeOffset? Ended { get; private set; }

    public ActivityKind? State { get; private set; }

    public int? Percent { get; private set; }

    public IReadOnlyList<ActivityEntry> Entries => _entries;

    internal int EntryCount => _entries.Count;

    internal void Append(ActivityEntry entry) => _entries.Add(entry);

    internal void End(DateTimeOffset ended, ActivityKind state)
    {
        Ended = ended;
        State = state;
    }

    /// <summary>
    /// Updates the existing progress row and returns <c>false</c> when the run has no progress row
    /// yet, so the caller appends exactly one.
    /// </summary>
    internal bool TryReplaceProgress(int percent, string stage)
    {
        Percent = percent;
        if (_progressIndex < 0)
            return false;
        _entries[_progressIndex] = _entries[_progressIndex] with { Text = stage };
        return true;
    }

    internal void AppendProgress(DateTimeOffset at, int percent, string stage)
    {
        Percent = percent;
        _entries.Add(new ActivityEntry(at, ActivityKind.Progress, Scope, stage, null));
        _progressIndex = _entries.Count - 1;
    }

    /// <summary>
    /// Drops the oldest row to satisfy retention. A dropped progress row is forgotten, so the next
    /// update appends a fresh one rather than editing a row that no longer exists.
    /// </summary>
    internal void DropOldest()
    {
        _entries.RemoveAt(0);
        if (_progressIndex >= 0)
            _progressIndex = _progressIndex == 0 ? -1 : _progressIndex - 1;
    }
}

/// <summary>
/// One view row of the dock: a run boundary carrying the run's title and start, or a divider that
/// marks a new book without clearing what came before.
/// </summary>
internal sealed class ActivityGroup
{
    private ActivityGroup(
        ActivityRun? run,
        string title,
        DateTimeOffset? started,
        IReadOnlyList<ActivityEntry> entries)
    {
        Run = run;
        Title = title;
        Started = started;
        Entries = entries;
    }

    public ActivityRun? Run { get; }

    public string Title { get; }

    public DateTimeOffset? Started { get; }

    public bool IsDivider => Run is null;

    public IReadOnlyList<ActivityEntry> Entries { get; }

    internal static ActivityGroup ForRun(ActivityRun run, IReadOnlyList<ActivityEntry> entries) =>
        new(run, run.Title, run.Started, entries);

    internal static ActivityGroup ForDivider(string title) =>
        new(null, title, null, Array.Empty<ActivityEntry>());
}

/// <summary>
/// The session's activity history: ring buffer, run grouping, progress replacement, problem
/// filtering, and copy text. It is dependency-free so no WPF type or logger is reachable from it,
/// and it never reads the clock on its own.
/// </summary>
/// <remarks>
/// Retention keeps the newest <see cref="Capacity"/> rows across runs and dividers. A run's
/// boundary counts as a row, so a run disappears only after its last entry is dropped. Copy text is
/// timestamped lines in the log's own offset, so the copied text does not depend on the machine.
/// </remarks>
internal sealed class ActivityLog
{
    public const int Capacity = 500;

    private const string TimestampFormat = "HH:mm:ss";

    private readonly List<ActivityGroup> _groups = [];
    private readonly Func<DateTimeOffset> _clock;
    private int _rowCount;
    private int _sequence;

    public ActivityLog(Func<DateTimeOffset> clock) =>
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public ActivityRun BeginRun(ActivityScope scope, string title)
    {
        var run = new ActivityRun($"run-{++_sequence}", scope, title, _clock());
        _groups.Add(ActivityGroup.ForRun(run, run.Entries));
        AppendRow();
        return run;
    }

    public void Note(ActivityKind kind, ActivityScope scope, string text, string? detail = null)
    {
        CurrentRun().Append(new ActivityEntry(_clock(), kind, scope, text, detail));
        AppendRow();
    }

    /// <summary>
    /// Updates the run's progress in place and returns whether it appended a new row, so the dock
    /// knows whether retention or visibility may have changed.
    /// </summary>
    public bool SetProgress(ActivityRun run, int percent, string stage)
    {
        if (run.TryReplaceProgress(percent, stage))
            return false;
        run.AppendProgress(_clock(), percent, stage);
        AppendRow();
        return true;
    }

    public void EndRun(ActivityRun run, ActivityKind state, string text)
    {
        DateTimeOffset at = _clock();
        run.End(at, state);
        run.Append(new ActivityEntry(at, state, run.Scope, text, null));
        AppendRow();
    }

    public void Divider(string title)
    {
        _groups.Add(ActivityGroup.ForDivider(title));
        AppendRow();
    }

    public IReadOnlyList<ActivityGroup> Groups(bool problemsOnly = false) =>
        problemsOnly ? ProblemGroups() : _groups;

    public string CopyText(bool problemsOnly = false)
    {
        var builder = new StringBuilder();
        bool first = true;
        foreach (ActivityGroup group in Groups(problemsOnly))
        {
            if (!first)
                builder.Append('\n');
            first = false;
            if (group.Run is null)
            {
                builder.Append("-- ").Append(group.Title).Append(" --\n");
                continue;
            }
            AppendLine(builder, group.Started!.Value, group.Title, null);
            foreach (ActivityEntry entry in group.Entries)
                AppendLine(builder, entry.At, EntryText(entry), entry.Detail);
        }
        return builder.ToString().TrimEnd('\n');
    }

    private static void AppendLine(StringBuilder builder, DateTimeOffset at, string text, string? detail)
    {
        builder
            .Append(at.ToString(TimestampFormat, CultureInfo.InvariantCulture))
            .Append("  ")
            .Append(text)
            .Append('\n');
        if (!string.IsNullOrEmpty(detail))
            builder.Append("    ").Append(detail).Append('\n');
    }

    private static string EntryText(ActivityEntry entry) => entry.Kind switch
    {
        ActivityKind.Warning => "Warning: " + entry.Text,
        ActivityKind.Error => "Error: " + entry.Text,
        _ => entry.Text,
    };

    private ActivityRun CurrentRun()
    {
        if (_groups.Count > 0 && _groups[^1].Run is { } run)
            return run;
        return BeginRun(ActivityScope.App, "App");
    }

    private void AppendRow()
    {
        _rowCount++;
        while (_rowCount > Capacity && _groups.Count > 0)
        {
            DropOldestRow();
            _rowCount--;
        }
    }

    private void DropOldestRow()
    {
        ActivityGroup oldest = _groups[0];
        if (oldest.Run is null || oldest.Run.EntryCount == 0)
        {
            _groups.RemoveAt(0);
            return;
        }
        oldest.Run.DropOldest();
    }

    private List<ActivityGroup> ProblemGroups()
    {
        var kept = new List<ActivityGroup>();
        ActivityGroup? pendingDivider = null;
        foreach (ActivityGroup group in _groups)
        {
            if (group.Run is null)
            {
                pendingDivider = group;
                continue;
            }
            ActivityEntry[] problems = group.Run.Entries
                .Where(entry => entry.Kind is ActivityKind.Warning or ActivityKind.Error)
                .ToArray();
            if (problems.Length == 0)
            {
                pendingDivider = null;
                continue;
            }
            if (pendingDivider is not null)
                kept.Add(pendingDivider);
            pendingDivider = null;
            kept.Add(ActivityGroup.ForRun(group.Run, problems));
        }
        return kept;
    }
}
