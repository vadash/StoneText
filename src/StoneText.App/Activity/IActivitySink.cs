namespace StoneText.App.Activity;

/// <summary>
/// The narrow seam the shell writes facts through: everything the dock shows arrives here and
/// nowhere else. The sink owns the single <see cref="ActivityRun"/> its grouped rows attach to,
/// so callers never hold a run across awaits and a progress report never starts one.
/// </summary>
internal interface IActivitySink
{
    /// <summary>The run the next note attaches to, or null when no run is open.</summary>
    ActivityRun? CurrentRun { get; }

    /// <summary>Opens one run group and makes it the current run.</summary>
    void BeginRun(ActivityScope scope, string title);

    /// <summary>Appends one fact to the current run, opening an App run when none is open.</summary>
    void Note(ActivityKind kind, ActivityScope scope, string text, string? detail = null);

    /// <summary>
    /// Replaces the current run's progress row in place. A run with no open progress row gains
    /// one, so a percentage never appends a row per tick.
    /// </summary>
    void SetProgress(int percent, string stage);

    /// <summary>Appends the run's closing row and clears the current run.</summary>
    void EndRun(ActivityKind state, string text);

    /// <summary>Marks a new book without clearing the history before it.</summary>
    void Divider(string title);
}
