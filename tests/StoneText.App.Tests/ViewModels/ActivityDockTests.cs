using System.Text.RegularExpressions;
using StoneText.App.Activity;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Voice;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Activity dock at the view-model seam: retention, run grouping, divider grouping,
/// problem filtering, copy text, follow state, failure expansion, and the log folder target,
/// plus the facts the shell composes (import, analysis, rename, merge, provider
/// availability, refused drops, voice save, configuration write, preview warm-up, randomize,
/// conversion) with no voice ids, service names, UUIDs, or stack traces in the strings.
/// </summary>
public sealed partial class ActivityDockTests
{
    private static readonly DateTimeOffset FixedAt =
        new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly Action<Action> MarshalInline = action => action();

    private static ActivityDockViewModel Dock(string? dataRoot = null, Func<DateTimeOffset>? clock = null)
    {
        string root = dataRoot ?? WorkPaths.NewCaseDirectory("activity-dock");
        return new ActivityDockViewModel(MarshalInline, root, clock ?? (() => FixedAt));
    }

    private static int ErrorCount(ActivityDockViewModel dock) =>
        dock.Groups.SelectMany(group => group.Rows).Count(row => row.Kind == ActivityKind.Error);

    private static IReadOnlyList<string> Messages(ActivityDockViewModel dock) =>
        [.. dock.Groups.SelectMany(group => group.Rows).Select(row => row.Message)];

    private static MainWindowViewModel Model(
        string dataRoot,
        AnalyzeRun? analyze = null,
        TtsProviderRegistry? providers = null,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        Func<DateTimeOffset>? clock = null,
        Func<int, WorkerLoadSample?>? workerLoadProbe = null)
    {
        BookWorkflow workflow = analyze is null
            ? BookWorkflowFixture.Open(dataRoot)
            : BookWorkflowFixture.Open(dataRoot, analyzeRun: analyze);
        return new MainWindowViewModel(
            workflow,
            providers ?? TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(dataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(dataRoot),
            transcribe: (_, _) => Task.FromResult<IReadOnlyList<SttProtocol.SttWord>>([]),
            save: save ?? ((_, _) => throw new InvalidOperationException("save is not wired")),
            clock: clock,
            workerLoadProbe: workerLoadProbe);
    }

    [Fact]
    public void The_dock_opens_expanded_at_two_hundred_with_follow_on()
    {
        ActivityDockViewModel dock = Dock();

        Assert.True(dock.IsExpanded);
        Assert.Equal(200, dock.Height);
        Assert.True(dock.IsFollowing);
        Assert.False(dock.ShowJumpToLatest);
        Assert.Equal(Path.Combine(dock.LogFolderPath), dock.LogFolderPath);
    }

    [Fact]
    public void The_dock_opens_on_the_problems_filter()
    {
        ActivityDockViewModel dock = Dock();

        Assert.True(dock.ProblemsOnly);
    }

    [Fact]
    public void Flat_lines_order_each_group_as_a_header_then_its_rows()
    {
        ActivityDockViewModel dock = Dock();
        dock.ProblemsOnly = false;
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "first book");
        dock.Note(ActivityKind.Error, ActivityScope.Book, "broken chapter");
        dock.Divider("second.epub");
        dock.BeginRun(ActivityScope.Book, "Analysis");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "Analysing");

        Assert.Equal(
            [ActivityLineKind.Header, ActivityLineKind.Entry, ActivityLineKind.Entry, ActivityLineKind.Divider, ActivityLineKind.Header, ActivityLineKind.Entry],
            dock.Lines.Select(line => line.Kind));
        Assert.Equal("Import", dock.Lines[0].Title);
        Assert.Equal("08:00:00", dock.Lines[0].StartedText);
        Assert.Equal("08:00:00", dock.Lines[1].TimeText);
        Assert.Equal("Error: broken chapter", dock.Lines[2].Message);
        Assert.True(dock.Lines[2].IsError);
        Assert.Equal("-- second.epub --", dock.Lines[3].DividerText);
        Assert.Equal(3, dock.Lines.Count(line => line.IsEntry));
        Assert.All(dock.Lines.Where(line => !line.IsEntry), line => Assert.Equal("", line.Message));
    }

    [Fact]
    public void Problems_rebuilds_the_flat_lines_to_problem_rows_under_their_run_boundary()
    {
        ActivityDockViewModel dock = Dock();
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "plain");
        dock.Note(ActivityKind.Warning, ActivityScope.Book, "wobbly chapter");
        dock.BeginRun(ActivityScope.Book, "Analysis");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "clean");

        dock.ProblemsOnly = true;

        Assert.Equal([ActivityLineKind.Header, ActivityLineKind.Entry], dock.Lines.Select(line => line.Kind));
        Assert.Equal("Import", dock.Lines[0].Title);
        Assert.Equal("Warning: wobbly chapter", dock.Lines[1].Message);
        Assert.True(dock.Lines[1].IsWarning);
    }

    [Fact]
    public void Appending_a_row_raises_the_lines_binding()
    {
        ActivityDockViewModel dock = Dock();
        dock.ProblemsOnly = false;
        var raised = new List<string?>();
        dock.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        dock.BeginRun(ActivityScope.Book, "Import");

        Assert.Contains(nameof(ActivityDockViewModel.Lines), raised);
        Assert.Single(dock.Lines);
    }

    [Fact]
    public void Retention_drops_the_oldest_facts_first()
    {
        ActivityDockViewModel dock = Dock();
        dock.ProblemsOnly = false;
        dock.BeginRun(ActivityScope.Book, "Import");
        for (int i = 0; i <= ActivityLog.Capacity; i++)
            dock.Note(ActivityKind.Note, ActivityScope.Book, $"fact {i}");

        Assert.True(dock.Groups.Count > 0);
        Assert.Equal(ActivityLog.Capacity - 1, dock.Groups.Sum(group => group.Rows.Count));
        Assert.Equal("fact 2", dock.Groups[0].Rows[0].Message);
        Assert.Equal($"fact {ActivityLog.Capacity}", dock.Groups[0].Rows[^1].Message);
    }

    [Fact]
    public void Notes_without_a_run_open_an_app_group_and_each_begin_starts_one()
    {
        ActivityDockViewModel dock = Dock();
        dock.ProblemsOnly = false;
        dock.Note(ActivityKind.Note, ActivityScope.Book, "before");
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "in import");

        Assert.Equal(["App", "Import"], dock.Groups.Select(group => group.Title));
        Assert.Equal("before", dock.Groups[0].Rows[0].Message);
    }

    [Fact]
    public void A_new_book_adds_a_divider_and_keeps_the_prior_group()
    {
        ActivityDockViewModel dock = Dock();
        dock.ProblemsOnly = false;
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "first book");
        dock.Divider("second.epub");
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "second book");

        Assert.Equal(3, dock.Groups.Count);
        Assert.True(dock.Groups[1].IsDivider);
        Assert.Equal("second.epub", dock.Groups[1].Title);
        Assert.Equal("first book", dock.Groups[0].Rows[0].Message);
        Assert.Contains("-- second.epub --", dock.CopyText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Problems_keeps_only_warning_and_error_rows_with_their_boundary()
    {
        ActivityDockViewModel dock = Dock();
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "plain");
        dock.Note(ActivityKind.Warning, ActivityScope.Book, "wobbly chapter");
        dock.Note(ActivityKind.Error, ActivityScope.Book, "broken chapter");
        dock.BeginRun(ActivityScope.Book, "Analysis");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "clean");

        dock.ProblemsOnly = true;

        Assert.Single(dock.Groups);
        Assert.Equal("Import", dock.Groups[0].Title);
        Assert.Equal(["Warning: wobbly chapter", "Error: broken chapter"], dock.Groups[0].Rows.Select(row => row.Message));
    }

    [Fact]
    public void Toggle_problems_flips_and_restores_the_full_list()
    {
        ActivityDockViewModel dock = Dock();
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "plain");
        dock.Note(ActivityKind.Error, ActivityScope.Book, "broken");

        Assert.True(dock.ProblemsOnly);
        Assert.Equal(1, dock.Groups.Sum(group => group.Rows.Count));

        dock.ToggleProblemsCommand.Execute(null);

        Assert.False(dock.ProblemsOnly);
        Assert.Equal(2, dock.Groups.Sum(group => group.Rows.Count));

        dock.ToggleProblemsCommand.Execute(null);

        Assert.True(dock.ProblemsOnly);
        Assert.Equal(1, dock.Groups.Sum(group => group.Rows.Count));
    }

    [Fact]
    public void Copy_text_timestamps_every_group_with_no_voice_ids()
    {
        ActivityDockViewModel dock = Dock(WorkPaths.NewCaseDirectory("activity-dock-copy"));
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "Imported book with 2 chapters.");
        dock.Note(ActivityKind.Error, ActivityScope.Book, "A chapter could not be read.");

        string text = dock.CopyText();

        Assert.Matches(new Regex(@"^\d{2}:\d{2}:\d{2}  ", RegexOptions.Multiline), text);
        Assert.Contains("Error: A chapter could not be read.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("en-US-", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Copy_command_writes_the_same_timestamped_text()
    {
        string? written = null;
        var dock = new ActivityDockViewModel(
            MarshalInline,
            WorkPaths.NewCaseDirectory("activity-dock-copy-command"),
            () => FixedAt,
            copyToClipboard: text => written = text);
        dock.ProblemsOnly = false;
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "Imported book with 2 chapters.");

        dock.CopyCommand.Execute(null);

        Assert.Equal(dock.CopyText(), written);
        Assert.StartsWith("08:00:00", written, StringComparison.Ordinal);
    }

    [Fact]
    public void Selected_copy_text_keeps_selection_order_and_indents_the_detail_line()
    {
        ActivityDockViewModel dock = Dock(WorkPaths.NewCaseDirectory("activity-dock-selected-copy"));
        dock.ProblemsOnly = false;
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "first fact");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "second fact", "the detail");
        ActivityLineViewModel first = dock.Lines.Single(line => line.Message == "first fact");
        ActivityLineViewModel second = dock.Lines.Single(line => line.Message == "second fact");

        string text = dock.SelectedCopyText([second, first]);

        Assert.Equal("08:00:00  second fact\n    the detail\n08:00:00  first fact", text);
    }

    [Fact]
    public void Selected_copy_text_falls_back_to_the_visible_log_when_no_entry_is_selected()
    {
        ActivityDockViewModel dock = Dock(WorkPaths.NewCaseDirectory("activity-dock-selected-boundaries"));
        dock.ProblemsOnly = false;
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "Imported book with 2 chapters.");
        dock.Divider("second.epub");
        dock.BeginRun(ActivityScope.Book, "Import");
        ActivityLineViewModel[] boundaries = [.. dock.Lines.Where(line => !line.IsEntry)];

        string text = dock.SelectedCopyText(boundaries);

        Assert.NotEmpty(boundaries);
        Assert.Equal(dock.CopyText(), text);
    }

    [Fact]
    public void Selected_copy_text_carries_the_error_word_on_an_error_row()
    {
        ActivityDockViewModel dock = Dock(WorkPaths.NewCaseDirectory("activity-dock-selected-error"));
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Error, ActivityScope.Book, "A chapter could not be read.");
        ActivityLineViewModel error = dock.Lines.Single(line => line.IsError);

        string text = dock.SelectedCopyText([error]);

        Assert.Equal("08:00:00  Error: A chapter could not be read.", text);
    }

    [Fact]
    public void Pause_follow_shows_jump_to_latest_and_resume_hides_it()
    {
        ActivityDockViewModel dock = Dock();

        dock.PauseFollow();

        Assert.False(dock.IsFollowing);
        Assert.True(dock.ShowJumpToLatest);

        dock.JumpToLatestCommand.Execute(null);

        Assert.True(dock.IsFollowing);
        Assert.False(dock.ShowJumpToLatest);
    }

    [Fact]
    public void A_failure_expands_a_collapsed_dock_without_touching_follow()
    {
        ActivityDockViewModel dock = Dock();
        dock.IsExpanded = false;
        dock.PauseFollow();

        dock.NoteFailure(ActivityScope.Book, "The import failed.");

        Assert.True(dock.IsExpanded);
        Assert.False(dock.IsFollowing);
        Assert.True(dock.ShowJumpToLatest);
        Assert.Equal(1, ErrorCount(dock));
    }

    [Fact]
    public void A_warning_leaves_a_collapsed_dock_collapsed()
    {
        ActivityDockViewModel dock = Dock();
        dock.IsExpanded = false;

        dock.Note(ActivityKind.Warning, ActivityScope.Book, "The last catalog is still in use.");

        Assert.False(dock.IsExpanded);
        Assert.Single(
            dock.Groups.SelectMany(group => group.Rows),
            row => row.Kind == ActivityKind.Warning);
    }

    [Fact]
    public void Open_log_folder_targets_the_data_logs_folder()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("activity-dock-logs");
        ActivityDockViewModel dock = Dock(dataRoot);
        string? opened = null;
        var scripting = new ActivityDockViewModel(
            MarshalInline, dataRoot, () => FixedAt, path => { opened = path; return true; });

        Assert.Equal(Path.Combine(dataRoot, "logs"), dock.LogFolderPath);

        scripting.OpenLogFolderCommand.Execute(null);

        Assert.Equal(Path.Combine(dataRoot, "logs"), opened);
    }

    [Fact]
    public void An_unavailable_provider_writes_exactly_one_error_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-provider");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var unavailable = ScriptedProviderDescriptions.Edge with
        {
            Available = false,
            AvailabilityReason = "the proxy refused the connection",
        };
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2), unavailable);
        var model = new MainWindowViewModel(
            BookWorkflowFixture.Open(dataRoot),
            new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(dataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(dataRoot));

        Assert.Equal(1, ErrorCount(model.Activity));
        string message = Messages(model.Activity).Single(m => m.Contains("Edge is unavailable", StringComparison.Ordinal));
        Assert.Contains("the proxy refused the connection", message, StringComparison.Ordinal);
        Assert.DoesNotContain("550e8400", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_refused_drop_writes_exactly_one_error_row_and_keeps_the_page_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-drop");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        MainWindowViewModel model = Model(dataRoot);

        await model.DropAsync(["notes.txt"]);

        Assert.Equal(1, ErrorCount(model.Activity));
        Assert.False(string.IsNullOrEmpty(model.BookFailureText));
        Assert.Contains(
            $"Error: {model.BookFailureText}",
            Messages(model.Activity),
            StringComparer.Ordinal);
    }
    [Fact]
    public async Task An_import_writes_a_chapter_count_fact_in_one_run_group()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-import");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Chapter 1 body")
            .AddChapter("Text/ch02.xhtml", "Chapter 2 body")
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "book.epub");
        MainWindowViewModel model = Model(dataRoot);
        model.Activity.ProblemsOnly = false;

        await model.RequestImportAsync(epub);

        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        Assert.Single(model.Activity.Groups);
        string text = string.Join("\n", Messages(model.Activity));
        Assert.Contains("2 chapters", text, StringComparison.Ordinal);
        Assert.Contains(".epub", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_import_adds_a_divider_and_keeps_the_first_run()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-import-divider");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        MainWindowViewModel model = Model(dataRoot);
        model.Activity.ProblemsOnly = false;
        string first = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "One")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "first.epub");
        string second = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Two")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "second.epub");

        await model.RequestImportAsync(first);
        await model.RequestImportAsync(second);

        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        Assert.True(model.Activity.Groups.Count >= 3);
        Assert.Contains(model.Activity.Groups, group => group.IsDivider);
        string text = model.Activity.CopyText();
        Assert.Contains("first.epub", text, StringComparison.Ordinal);
        Assert.Contains("second.epub", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analysis_writes_one_row_per_stage_and_a_completion_fact_with_no_percentage()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-analysis");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        const string json = """{"characters":[{"character_id":"1","display_name":"Tom","passage_count":1}]}""";
        AnalyzeRun analyze = (job, cancellation, progress, _) =>
        {
            progress?.Report(new WorkerProtocol.AnalysisProgress(10, "reading chapters"));
            progress?.Report(new WorkerProtocol.AnalysisProgress(40, "reading chapters"));
            progress?.Report(new WorkerProtocol.AnalysisProgress(80, "locating speakers"));
            return AnalysisResult.FromJson(json, "activity");
        };
        MainWindowViewModel model = Model(dataRoot, analyze);
        model.Activity.ProblemsOnly = false;
        await model.RequestImportAsync(epub);

        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlinePost());
        try
        {
            await model.AnalyzeAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        List<string> stageRows = Messages(model.Activity)
            .Where(message => message.StartsWith("Analysis stage", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(2, stageRows.Count);
        string text = string.Join("\n", Messages(model.Activity));
        Assert.Contains("1 character", text, StringComparison.Ordinal);
        Assert.Contains("1 chapter", text, StringComparison.Ordinal);
        Assert.Contains("seconds", text, StringComparison.Ordinal);
        Assert.DoesNotContain("complete 100%", text, StringComparison.Ordinal);
        Assert.False(model.Activity.HasProgress);
        Assert.Equal("", model.Activity.StateText);
    }

    [Fact]
    public async Task The_analysis_header_shows_elapsed_and_worker_load_then_clears_both()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-analysis-header");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        const string json = """{"characters":[{"character_id":"1","display_name":"Tom","passage_count":1}]}""";
        DateTimeOffset now = FixedAt;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int? probedProcessId = null;
        bool reportLoad = true;
        AnalyzeRun analyze = (_, _, progress, workerStarted) =>
        {
            workerStarted?.Invoke(4242);
            progress?.Report(new WorkerProtocol.AnalysisProgress(45, "analyzing text"));
            entered.SetResult();
            release.Task.GetAwaiter().GetResult();
            return AnalysisResult.FromJson(json, "activity");
        };
        Func<int, WorkerLoadSample?> probe = processId =>
        {
            probedProcessId = processId;
            return reportLoad ? new WorkerLoadSample(4_080_219_934, 312) : null;
        };
        MainWindowViewModel model = Model(dataRoot, analyze, clock: () => now, workerLoadProbe: probe);
        await model.RequestImportAsync(epub);

        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlinePost());
        Task run;
        try
        {
            run = model.AnalyzeAsync();
            await entered.Task;
            now += TimeSpan.FromSeconds(90);
            model.UpdateAnalysisHeader();

            Assert.Equal("analyzing text", model.Activity.StateText);
            Assert.Equal("· 1:30", model.Activity.ElapsedText);
            Assert.Equal("· RAM 3.8 GB · CPU 312%", model.Activity.WorkerLoadText);
            Assert.True(model.Activity.HasElapsed);
            Assert.True(model.Activity.HasWorkerLoad);
            Assert.False(model.Activity.HasProgress);
            Assert.Equal(4242, probedProcessId);
            Assert.DoesNotContain("RAM", model.Activity.StateText, StringComparison.Ordinal);
            Assert.DoesNotContain("CPU", model.Activity.StateText, StringComparison.Ordinal);
            Assert.DoesNotContain(
                Messages(model.Activity),
                message => message.Contains("RAM", StringComparison.Ordinal) || message.Contains("CPU", StringComparison.Ordinal));

            reportLoad = false;
            model.UpdateAnalysisHeader();
            Assert.Equal("", model.Activity.WorkerLoadText);
            Assert.Equal("· 1:30", model.Activity.ElapsedText);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        release.SetResult();
        await run;

        Assert.Equal("", model.Activity.ElapsedText);
        Assert.Equal("", model.Activity.WorkerLoadText);
        Assert.Equal("", model.Activity.StateText);
    }

    [Fact]
    public async Task An_analysis_failure_writes_exactly_one_error_row_with_the_page_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-analysis-failure");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        MainWindowViewModel model = Model(
            dataRoot,
            (job, cancellation, progress, _) => throw new AnalysisFailedException("The worker stopped early.", AnalysisFailureKind.WorkerReported));
        await model.RequestImportAsync(epub);

        await model.AnalyzeAsync();

        Assert.Equal("The worker stopped early.", model.BookFailureText);
        Assert.Equal(1, ErrorCount(model.Activity));
    }

    [Fact]
    public async Task Rename_and_merge_notes_use_display_names_only()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-review");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\" Anna said, \"Hi.\"")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "book.epub");
        const string json = """
            {"characters":[
              {"character_id":"1","display_name":"Tom","passage_count":1},
              {"character_id":"2","display_name":"Anna","passage_count":1},
              {"character_id":"3","display_name":"Bea","passage_count":1}]}
            """;
        MainWindowViewModel model = Model(dataRoot, (_, _, _, _) => AnalysisResult.FromJson(json, "activity"));
        model.Activity.ProblemsOnly = false;
        await model.RequestImportAsync(epub);
        await model.AnalyzeAsync();
        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);

        var tom = model.ReviewRows.Single(row => row.CharacterId == "1");
        tom.ProposedName = "Tommy";
        model.RenameCommand.Execute(new[] { tom });

        var anna = model.ReviewRows.Single(row => row.CharacterId == "2");
        var bea = model.ReviewRows.Single(row => row.CharacterId == "3");
        model.MergeCommand.Execute(new[] { anna, bea });

        string text = string.Join("\n", Messages(model.Activity));
        Assert.Contains("Tom", text, StringComparison.Ordinal);
        Assert.Contains("Tommy", text, StringComparison.Ordinal);
        Assert.Contains("Anna", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"1\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"2\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_catalog_refresh_writes_a_voice_count_fact()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-catalog");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(
                ReadyWorkflow.Catalog(),
                ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)));
        int voices = ready.Workflow.ReadSnapshot().Catalog?.Records.Count ?? 0;
        Assert.True(voices > 0);
        var model = new MainWindowViewModel(
            ready.Workflow,
            new TtsProviderRegistry(),
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot));
        model.Activity.ProblemsOnly = false;

        await model.Casting.RefreshAsync();

        Assert.Contains(
            $"{voices} voices",
            string.Join("\n", Messages(model.Activity)),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_skipped_warmup_voice_writes_one_warning_row_and_stays_collapsed()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-warmup-warning");
        int rejected = 0;
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Exchange(ref rejected, 1) == 0)
                {
                    throw new TtsFailedException(
                        "The service rejected the request.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.InvalidRequest);
                }
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                    request, settings, cancellation);
            });
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        var model = new MainWindowViewModel(
            ready.Workflow,
            new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot));
        model.Activity.IsExpanded = false;

        await model.Casting.RefreshAsync();
        await model.Casting.WaitForWarmupAsync();

        var rows = model.Activity.Groups.SelectMany(group => group.Rows).ToArray();
        ActivityRowViewModel warning = Assert.Single(rows, row => row.Kind == ActivityKind.Warning);
        Assert.Contains("could not be prepared", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, row => row.Kind == ActivityKind.Error);
        Assert.False(model.Activity.IsExpanded);
    }

    [Fact]
    public void Randomize_writes_a_filled_count_fact()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-randomize");
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            new ScriptedProvider(
                ReadyWorkflow.Catalog(),
                ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)),
            assignVoices: false);
        var model = new MainWindowViewModel(
            ready.Workflow,
            new TtsProviderRegistry(),
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot));
        model.Activity.ProblemsOnly = false;
        BookSnapshot snapshot = ready.Workflow.ReadSnapshot();
        ready.Workflow.AssignVoice(snapshot.Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator), new VoiceReference(EdgeProvider.ProviderId, ReadyBook.NarratorVoice), CastingChoices.None);
        ready.Workflow.AssignVoice(snapshot.Cast.Roles.Single(role => role.Kind == CastRoleKind.UnknownSpeaker), new VoiceReference(EdgeProvider.ProviderId, ReadyBook.UnknownVoice), CastingChoices.None);
        ready.Workflow.AssignVoice(snapshot.Cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackFemale), snapshot.Cast.Catalog!.Records.First(record =>
            record.Reference.Provider == ScriptedProviderDescriptions.WavProviderId
            && record.Gender == VoiceGender.Female).Reference, CastingChoices.None);
        ready.Workflow.AssignVoice(snapshot.Cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackMale), snapshot.Cast.Catalog!.Records.First(record =>
            record.Reference.Provider == ScriptedProviderDescriptions.WavProviderId
            && record.Gender == VoiceGender.Male).Reference, CastingChoices.None);
        model.Casting.RefreshRoles();

        Assert.True(model.Casting.RandomizeCommand.CanExecute(null));
        model.Casting.RandomizeCommand.Execute(null);

        Assert.Contains("Randomize", string.Join("\n", Messages(model.Activity)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversion_writes_phase_rows_a_completion_fact_and_no_chunk_rows()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-conversion");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        var model = new MainWindowViewModel(
            ready.Workflow,
            new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot));
        model.Activity.ProblemsOnly = false;

        await model.StartConversionAsync();

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        List<string> milestones = Messages(model.Activity)
            .Where(message => message.StartsWith("Synthesis reached", StringComparison.Ordinal))
            .ToList();
        string text = string.Join("\n", Messages(model.Activity));
        Assert.Contains("Conversion started", text, StringComparison.Ordinal);
        Assert.Contains("complete", text, StringComparison.OrdinalIgnoreCase);
        Assert.True(milestones.Count <= 3, $"expected at most the quarter milestones, saw {milestones.Count}");
    }

    [Fact]
    public async Task A_failed_conversion_writes_exactly_one_error_row_with_the_page_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-conversion-failure");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) => throw new TtsFailedException("The voice is gone.", TtsFailureKind.WorkerReported));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        var model = new MainWindowViewModel(
            ready.Workflow,
            new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot));

        await model.StartConversionAsync();

        Assert.False(string.IsNullOrEmpty(model.ConversionFailureText));
        Assert.Equal(1, ErrorCount(model.Activity));
        string text = string.Join("\n", Messages(model.Activity));
        Assert.DoesNotContain("at StoneText", text, StringComparison.Ordinal);
        Assert.DoesNotContain("System.", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs the callback inline on the reporting thread, mirroring the production UI-thread
    /// delivery order that Progress{T} gives the view model.
    /// </summary>
    private sealed class InlinePost : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }
}
