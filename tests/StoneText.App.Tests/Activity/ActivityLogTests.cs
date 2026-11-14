using StoneText.App.Activity;
using Xunit;

namespace StoneText.App.Tests.Activity;

/// <summary>
/// Pure retention, grouping, progress-replacement, problem-filter, and copy-text rules of the
/// activity log. No clock is read from the environment: every test drives an explicit one.
/// </summary>
public sealed class ActivityLogTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 14, 9, 41, 0, TimeSpan.Zero);

    [Fact]
    public void Capacity_keeps_the_newest_rows()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);
        log.BeginRun(ActivityScope.Book, "Import");

        for (int index = 1; index <= 600; index++)
            log.Note(ActivityKind.Note, ActivityScope.Book, $"note {index}");

        IReadOnlyList<ActivityGroup> groups = log.Groups();

        Assert.Equal(ActivityLog.Capacity, RowCount(groups));
        Assert.Equal("note 102", groups[0].Entries[0].Text);
        Assert.Equal("note 600", groups[0].Entries[^1].Text);
    }

    [Fact]
    public void Begin_run_groups_following_notes_in_order()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);

        ActivityRun run = log.BeginRun(ActivityScope.Book, "Import");
        clock.Advance(5);
        log.Note(ActivityKind.Note, ActivityScope.Book, "Imported 2 chapters.");

        ActivityGroup group = Assert.Single(log.Groups());
        Assert.False(group.IsDivider);
        Assert.Same(run, group.Run);
        Assert.Equal("run-1", run.Id);
        Assert.Equal("Import", group.Title);
        Assert.Equal(Start, group.Started);
        Assert.Equal("Imported 2 chapters.", Assert.Single(group.Entries).Text);
        Assert.Equal(Start.AddSeconds(5), group.Entries[0].At);
    }

    [Fact]
    public void Repeated_progress_updates_one_row_in_place()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);
        ActivityRun run = log.BeginRun(ActivityScope.Book, "Analysis");

        for (int percent = 1; percent <= 20; percent++)
        {
            log.SetProgress(run, percent, $"Analysing stage {percent}");
            clock.Advance(1);
        }

        ActivityEntry entry = Assert.Single(log.Groups()[0].Entries);
        Assert.Equal(ActivityKind.Progress, entry.Kind);
        Assert.Equal("Analysing stage 20", entry.Text);
        Assert.Equal(20, run.Percent);
    }

    [Fact]
    public void Divider_keeps_prior_groups_in_order()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);
        log.BeginRun(ActivityScope.Book, "Import");
        log.Note(ActivityKind.Note, ActivityScope.Book, "Imported 2 chapters.");
        clock.Advance(30);

        log.Divider("Second book");

        log.BeginRun(ActivityScope.Book, "Import");
        log.Note(ActivityKind.Note, ActivityScope.Book, "Imported 3 chapters.");

        IReadOnlyList<ActivityGroup> groups = log.Groups();
        Assert.Equal(3, groups.Count);
        Assert.Equal("Import", groups[0].Title);
        Assert.Equal("Imported 2 chapters.", groups[0].Entries[0].Text);
        Assert.True(groups[1].IsDivider);
        Assert.Equal("Second book", groups[1].Title);
        Assert.Null(groups[1].Started);
        Assert.Equal("Import", groups[2].Title);
        Assert.Equal("Imported 3 chapters.", groups[2].Entries[0].Text);
    }

    [Fact]
    public void Problems_only_keeps_problem_rows_with_their_run_boundary()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);
        log.BeginRun(ActivityScope.Review, "Review");
        log.Note(ActivityKind.Note, ActivityScope.Review, "Renamed 3 speakers.");
        ActivityRun failed = log.BeginRun(ActivityScope.Conversion, "Conversion");
        log.Note(ActivityKind.Note, ActivityScope.Conversion, "Started 4 chapter parts.");
        log.Note(ActivityKind.Warning, ActivityScope.Conversion, "Fell back to the default voice.");
        log.EndRun(failed, ActivityKind.Error, "Conversion failed.");

        ActivityGroup group = Assert.Single(log.Groups(problemsOnly: true));

        Assert.Same(failed, group.Run);
        Assert.Equal("Conversion", group.Title);
        Assert.Equal(2, group.Entries.Count);
        Assert.Equal("Fell back to the default voice.", group.Entries[0].Text);
        Assert.Equal("Conversion failed.", group.Entries[1].Text);
    }

    [Fact]
    public void Problems_only_keeps_the_divider_before_a_problem_run()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);
        log.BeginRun(ActivityScope.Book, "Import");
        log.Note(ActivityKind.Note, ActivityScope.Book, "Imported 2 chapters.");
        log.Divider("Second book");
        log.BeginRun(ActivityScope.Casting, "Casting");
        log.Note(ActivityKind.Error, ActivityScope.Casting, "Casting failed.");

        IReadOnlyList<ActivityGroup> groups = log.Groups(problemsOnly: true);

        Assert.Equal(2, groups.Count);
        Assert.Equal("Second book", groups[0].Title);
        Assert.Equal("Casting", groups[1].Title);
    }

    [Fact]
    public void Copy_text_is_timestamped_groups_with_no_ids()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);
        ActivityRun run = log.BeginRun(ActivityScope.Book, "Import");
        clock.Advance(5);
        log.Note(ActivityKind.Note, ActivityScope.Book, "Imported 2 chapters.", "Source: EPUB");
        clock.Advance(5);
        log.Note(ActivityKind.Warning, ActivityScope.Book, "Provider unavailable.");
        clock.Advance(5);
        log.Divider("Second book");

        Assert.Equal(
            "09:41:00  Import\n"
                + "09:41:05  Imported 2 chapters.\n"
                + "    Source: EPUB\n"
                + "09:41:10  Warning: Provider unavailable.\n"
                + "\n-- Second book --",
            log.CopyText());
        Assert.DoesNotContain(run.Id, log.CopyText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Failure_ending_a_run_appends_one_error_row()
    {
        var clock = new Clock();
        var log = new ActivityLog(() => clock.Now);
        ActivityRun run = log.BeginRun(ActivityScope.Casting, "Casting");
        log.Note(ActivityKind.Note, ActivityScope.Casting, "Assigned 4 speakers.");
        clock.Advance(30);

        log.EndRun(run, ActivityKind.Error, "Casting failed.");

        Assert.Equal(ActivityKind.Error, run.State);
        Assert.Equal(Start.AddSeconds(30), run.Ended);
        IReadOnlyList<ActivityEntry> entries = log.Groups()[0].Entries;
        Assert.Single(entries, entry => entry.Kind == ActivityKind.Error);
        Assert.Equal("Casting failed.", entries[^1].Text);
    }

    private static int RowCount(IReadOnlyList<ActivityGroup> groups) =>
        groups.Sum(group => group.IsDivider ? 1 : 1 + group.Entries.Count);

    private sealed class Clock
    {
        public DateTimeOffset Now { get; private set; } = Start;

        public void Advance(int seconds) => Now = Now.AddSeconds(seconds);
    }
}
