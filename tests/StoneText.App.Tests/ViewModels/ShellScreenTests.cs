using System.Text.RegularExpressions;
using StoneText.App.Activity;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The shell at the ViewModel seam: one active screen at a time, one status line per screen, the
/// Activity dock that carries the session's facts and failures, the lock mark the rail shows, and
/// the launch screen a recovery offer or a Start chooses.
/// </summary>
public sealed class ShellScreenTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static readonly Action<Action> MarshalInline = action => action();

    private static int ErrorRows(MainWindowViewModel model) =>
        model.Activity.Lines.Count(line => line.IsError);

    private static IReadOnlyList<string> ActivityMessages(MainWindowViewModel model) =>
        [.. model.Activity.Lines.Where(line => line.IsEntry).Select(line => line.Message)];

    private static string NewDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string TwoChapterEpub(string caseDirectory) => EpubBuilder.Book()
        .AddChapter("Text/ch01.xhtml", "Chapter 1 body")
        .AddChapter("Text/ch02.xhtml", "Chapter 2 body")
        .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
        .Build(caseDirectory, "book.epub");

    /// <summary>
    /// A ready book whose conversion stops inside synthesis until the test releases it, so the
    /// live lock and the live stage text are readable before the run settles.
    /// </summary>
    private static GatedConversion GatedModel(string caseDirectory)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = GatedProvider(entered, release);
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, requestedConcurrency: 1);
        var model = new MainWindowViewModel(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));
        return new GatedConversion(ready.Workflow, model, entered, release);
    }

    /// <summary>
    /// The same gated book, except the window opens on an imported but unanalyzed workflow, so the
    /// model runs the analysis itself: the review rows exist exactly as they do for a user who
    /// analyses before Start, and the lock can be checked against live rows.
    /// </summary>
    private static GatedConversion GatedModelAnalyzedByModel(string caseDirectory)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = GatedProvider(entered, release);
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        AnalysisResult? canned = null;
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => ReadyWorkflow.ConversionId,
            (_, _, _, _) => canned!,
            new TtsProviderRegistry([provider, ScriptedProviderDescriptions.OfflineCastingProvider()]),
            outputPolicy: null,
            requestedConcurrency: 1,
            identitySource: null,
            exportConcurrency: 4,
            exportEncoderFactory: () => new ScriptedOpusEncoder());
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
            .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ready.epub");
        workflow.Import(epub);
        canned = ReadyBook.AnalysisForChapters(workflow.ReadSnapshot().Import!.Chapters);
        var model = new MainWindowViewModel(workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        return new GatedConversion(workflow, model, entered, release);
    }

    /// <summary>Synthesizes only once the test releases it, after the run has entered synthesis.</summary>
    private static ScriptedProvider GatedProvider(
        TaskCompletionSource entered,
        TaskCompletionSource release) => new(
        ReadyWorkflow.Catalog(),
        (request, settings, cancellation) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            cancellation.ThrowIfCancellationRequested();
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, cancellation);
        },
        ScriptedProviderDescriptions.EdgeWithConcurrency(1));

    /// <summary>Cancels the gated run and waits for the workflow's own settlement.</summary>
    private static async Task CancelAndSettleAsync(GatedConversion gated)
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gated.Workflow.ConversionSettled += () => settled.TrySetResult();
        gated.Model.CancelConversionCommand.Execute(null);
        gated.Release.TrySetResult();
        await settled.Task.WaitAsync(Wait);
    }

    [Fact]
    public void A_blank_book_opens_on_book_with_a_status_line_per_screen()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-blank")));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.IsBookActive);
        Assert.False(model.IsReviewActive);
        Assert.False(model.IsCastingActive);
        Assert.False(model.IsConversionActive);
        Assert.False(string.IsNullOrWhiteSpace(model.BookScreenStatus));
        Assert.False(string.IsNullOrWhiteSpace(model.ReviewScreenStatus));
        Assert.False(string.IsNullOrWhiteSpace(model.CastingScreenStatus));
        Assert.Equal("Not started", model.ConversionScreenStatus);
        Assert.False(model.HasBookLock);
        Assert.Equal("", model.BookLockReason);
        // No provider is wired and no failure happened, so the dock opens with no rows at all.
        Assert.True(model.Activity.IsExpanded);
        Assert.Equal(ActivityDockViewModel.DefaultHeight, model.Activity.Height);
        Assert.Empty(model.Activity.Lines);
    }

    [Fact]
    public void Rail_reads_four_numbered_screens_and_an_optional_carry_over()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-rail-map")));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        Assert.Equal(
            ["Book", "Review", "Carry-over", "Casting", "Conversion"],
            model.RailEntries.Select(entry => entry.Title));
        Assert.Equal(
            ["1", "2", "Optional", "3", "4"],
            model.RailEntries.Select(entry => entry.Marker));
        Assert.Equal(
            ["Step 1 of 4", "Step 2 of 4", "Optional", "Step 3 of 4", "Step 4 of 4"],
            [
                model.BookStepText,
                model.ReviewStepText,
                model.CarryOverStepText,
                model.CastingStepText,
                model.ConversionStepText,
            ]);

        RailEntryViewModel carryOver = Assert.Single(
            model.RailEntries,
            entry => entry.Screen == AppScreen.CarryOver);
        Assert.False(carryOver.ShowCommand.CanExecute(null));
        Assert.All(model.RailEntries, entry => Assert.False(string.IsNullOrWhiteSpace(entry.StatePhrase)));
    }

    [Fact]
    public async Task An_imported_two_chapter_book_names_its_chapter_count_and_no_characters()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shell-imported");
        string epub = TwoChapterEpub(caseDirectory);
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await model.DropAsync([epub]);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.Equal("2 of 2 chapters included", model.BookScreenStatus);
        Assert.Equal("2 of 2 chapters included", model.ChapterCountText);
        Assert.Equal("No characters", model.ReviewScreenStatus);
        Assert.False(model.HasBookFailure);

        model.Rows[0].Included = false;

        Assert.Equal("1 of 2 chapters included", model.BookScreenStatus);
        Assert.Equal("1 of 2 chapters included", model.ChapterCountText);
    }

    [Fact]
    public async Task Rail_commands_move_the_active_screen_and_keep_one_dock_history()
    {
        GatedConversion gated = GatedModel(WorkPaths.NewCaseDirectory("shell-rail"));
        gated.Model.Activity.ProblemsOnly = false;
        gated.Model.StartConversionCommand.Execute(null);
        await gated.Entered.Task.WaitAsync(Wait);
        try
        {
            Assert.Equal(AppScreen.Conversion, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsConversionActive);
            Assert.False(gated.Model.IsCastingActive);
            ConversionStatus live = gated.Workflow.ReadSnapshot().Conversion;
            Assert.Contains(
                $"{live.TotalChunks} chunks", gated.Model.Activity.StateText, StringComparison.Ordinal);
            Assert.Contains(
                $"{live.TotalParts} chapter parts", gated.Model.Activity.StateText, StringComparison.Ordinal);
            Assert.Equal("In progress", gated.Model.ConversionScreenStatus);
            RailEntryViewModel conversionEntry = Assert.Single(
                gated.Model.RailEntries,
                entry => entry.Screen == AppScreen.Conversion);
            Assert.Equal("In progress", conversionEntry.StatePhrase);
            ActivityGroupViewModel conversion = Assert.Single(gated.Model.Activity.Groups, group => group.Title == "Conversion");
            int conversionRows = conversion.Rows.Count;
            Assert.Contains(
                conversion.Rows,
                row => row.Message.StartsWith("Conversion started", StringComparison.Ordinal));

            gated.Model.ShowCastingCommand.Execute(null);

            Assert.Equal(AppScreen.Casting, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsCastingActive);
            Assert.False(gated.Model.IsConversionActive);

            gated.Model.ShowReviewCommand.Execute(null);

            Assert.Equal(AppScreen.Review, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsReviewActive);

            gated.Model.ShowBookCommand.Execute(null);

            Assert.Equal(AppScreen.Book, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsBookActive);
            Assert.False(gated.Model.IsReviewActive);

            // The conversion is still one run with its one start fact: moving screens never
            // re-opens it, repeats a fact, or adds a second run boundary.
            ActivityGroupViewModel after = Assert.Single(gated.Model.Activity.Groups, group => group.Title == "Conversion");
            Assert.Equal(conversionRows, after.Rows.Count);
            Assert.Equal(
                1,
                after.Rows.Count(row => row.Message.StartsWith("Conversion started", StringComparison.Ordinal)));
            Assert.Equal(
                gated.Model.Activity.Groups.Count,
                gated.Model.Activity.Lines.Count(line => line.IsHeader));
        }
        finally
        {
            await CancelAndSettleAsync(gated);
        }
    }

    [Fact]
    public void A_name_filter_survives_leaving_and_returning_to_casting()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-name-filter")));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        model.Casting.NameFilter = "Aria";

        model.ShowReviewCommand.Execute(null);
        Assert.Equal(AppScreen.Review, model.ActiveScreen);
        Assert.Equal("Aria", model.Casting.NameFilter);

        model.ShowCastingCommand.Execute(null);

        Assert.Equal(AppScreen.Casting, model.ActiveScreen);
        Assert.Equal("Aria", model.Casting.NameFilter);
        Assert.True(model.Casting.ClearNameFilterCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_failed_drop_is_one_error_row_and_the_page_line_stays()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shell-bottom");
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        string textFile = Path.Combine(caseDirectory, "notes.txt");
        File.WriteAllText(textFile, "Plain text is not a book.");

        await model.DropAsync([textFile]);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.HasBookFailure);
        string pageLine = model.BookFailureText;
        Assert.Equal(1, ErrorRows(model));
        Assert.Contains($"Error: {pageLine}", ActivityMessages(model), StringComparer.Ordinal);

        model.ShowReviewCommand.Execute(null);

        // The dock row is not restated per screen, and the page line survives the move.
        Assert.Equal(1, ErrorRows(model));
        Assert.Equal(pageLine, model.BookFailureText);

        model.ShowBookCommand.Execute(null);

        Assert.Equal(1, ErrorRows(model));
        Assert.Equal(pageLine, model.BookFailureText);
    }

    [Fact]
    public void No_error_row_appears_while_every_provider_is_available()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-footer-silent")));
        var provider = ScriptedProviderDescriptions.OfflineCastingProvider();
        var model = new MainWindowViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        // A healthy provider writes no row at all: its picker band already names it.
        model.ShowCastingCommand.Execute(null);

        Assert.True(model.IsCastingActive);
        Assert.Equal(0, ErrorRows(model));
        Assert.DoesNotContain(ActivityMessages(model), message =>
            message.Contains("Phonon", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unavailable_provider_is_exactly_one_error_row_naming_it_and_its_reason()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-footer-provider")));
        TtsProviderDescription unavailable = ScriptedProviderDescriptions.Edge with
        {
            Available = false,
            AvailabilityReason = "the Edge worker script is missing: edge_worker.py",
        };
        var edge = new ScriptedProvider(
            ScriptedProviderDescriptions.FallbackVoices(),
            (TtsSynthesisRequest _, TtsSynthesisSettings _, CancellationToken _) =>
                throw new NotSupportedException("A shell test never synthesizes."),
            unavailable);
        var phonon = ScriptedProviderDescriptions.OfflineCastingProvider();
        var model = new MainWindowViewModel(
            workflow, new TtsProviderRegistry(edge, phonon), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        Assert.Equal(1, ErrorRows(model));
        string message = Assert.Single(ActivityMessages(model), row =>
            row.Contains("Edge", StringComparison.Ordinal));
        Assert.Contains("the Edge worker script is missing: edge_worker.py", message, StringComparison.Ordinal);
        // The healthy provider stays out: its band already names it.
        Assert.DoesNotContain(ActivityMessages(model), row =>
            row.Contains("Phonon", StringComparison.Ordinal));
    }

    [Fact]
    public void The_dock_defaults_expanded_at_two_hundred()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-dock-default")));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        Assert.True(model.Activity.IsExpanded);
        Assert.Equal(200, model.Activity.Height);
        Assert.True(model.Activity.IsFollowing);
        Assert.True(model.Activity.ProblemsOnly);
    }

    [Fact]
    public async Task A_failure_expands_a_collapsed_dock_with_exactly_one_error_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shell-dock-failure");
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        string textFile = Path.Combine(caseDirectory, "notes.txt");
        File.WriteAllText(textFile, "Plain text is not a book.");
        model.Activity.IsExpanded = false;

        await model.DropAsync([textFile]);

        Assert.True(model.Activity.IsExpanded);
        Assert.Equal(1, ErrorRows(model));
        Assert.True(model.HasBookFailure);
    }

    [Fact]
    public void Problems_keeps_problem_rows_with_their_run_boundary()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-dock-problems")));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        ActivityDockViewModel dock = model.Activity;
        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "plain fact");
        dock.Note(ActivityKind.Error, ActivityScope.Book, "broken chapter");
        dock.BeginRun(ActivityScope.Book, "Analysis");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "clean fact");

        dock.ProblemsOnly = true;

        ActivityGroupViewModel group = Assert.Single(dock.Groups);
        Assert.Equal("Import", group.Title);
        Assert.Equal(["Error: broken chapter"], group.Rows.Select(row => row.Message));
    }

    [Fact]
    public void Copy_text_is_timestamped()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-dock-copy")));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        model.Activity.ProblemsOnly = false;
        model.Activity.BeginRun(ActivityScope.Book, "Import");
        model.Activity.Note(ActivityKind.Note, ActivityScope.Book, "Imported a book with 2 chapters.");

        string text = model.Activity.CopyText();

        Assert.Matches(new Regex(@"^\d{2}:\d{2}:\d{2}  ", RegexOptions.Multiline), text);
        Assert.Contains("Imported a book with 2 chapters.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_switches_to_conversion_and_cancelling_settles()
    {
        GatedConversion gated = GatedModel(WorkPaths.NewCaseDirectory("shell-start"));
        try
        {
            gated.Model.StartConversionCommand.Execute(null);

            Assert.Equal(AppScreen.Conversion, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsConversionActive);
            await gated.Entered.Task.WaitAsync(Wait);
            Assert.True(gated.Model.IsConverting);
        }
        finally
        {
            await CancelAndSettleAsync(gated);
        }
        Assert.False(gated.Model.IsConverting);
    }

    [Fact]
    public async Task The_theme_toggle_stays_available_under_a_book_lock()
    {
        GatedConversion gated = GatedModel(WorkPaths.NewCaseDirectory("shell-theme-lock"));
        gated.Model.StartConversionCommand.Execute(null);
        await gated.Entered.Task.WaitAsync(Wait);
        try
        {
            Assert.True(gated.Model.HasBookLock);
            Assert.True(gated.Model.ToggleThemeCommand.CanExecute(null));
            bool wasDark = gated.Model.IsDarkTheme;

            gated.Model.ToggleThemeCommand.Execute(null);

            Assert.Equal(!wasDark, gated.Model.IsDarkTheme);
        }
        finally
        {
            await CancelAndSettleAsync(gated);
        }
    }

    [Fact]
    public async Task An_offered_unfinished_conversion_opens_conversion()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("shell-recovery"), commits: 1);
        var model = new MainWindowViewModel(ready.Workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));

        Assert.True(model.IsRecoveryOffered);
        Assert.Equal(AppScreen.Conversion, model.ActiveScreen);
        Assert.True(model.IsConversionActive);
        Assert.False(model.IsBookActive);
        Assert.True(model.HasBookLock);
        Assert.False(string.IsNullOrWhiteSpace(model.BookLockReason));
    }

    [Fact]
    public async Task A_written_checkpoint_locks_the_rail_while_the_data_stays_readable()
    {
        GatedConversion gated = GatedModelAnalyzedByModel(WorkPaths.NewCaseDirectory("shell-locked"));
        // The window's own order: import, analyze, cast, then Start. The review rows only exist
        // because the model's analysis filled them, so the lock is checked against live rows.
        await gated.Model.AnalyzeAsync();
        gated.Workflow.RefreshCatalog(CancellationToken.None);
        ReadyWorkflow.AssignEveryRole(gated.Workflow);
        string[] reviewNames = [.. gated.Model.ReviewRows.Select(row => row.ProposedName)];
        int roleRowCount = gated.Model.Casting.RoleRows.Count;
        Assert.NotEmpty(reviewNames);
        Assert.NotEmpty(gated.Model.Casting.RoleRows);
        Assert.True(gated.Model.CanEditReview);
        Assert.True(gated.Model.StartConversionCommand.CanExecute(null));

        gated.Model.StartConversionCommand.Execute(null);
        await gated.Entered.Task.WaitAsync(Wait);
        try
        {
            Assert.True(gated.Model.HasBookLock);
            Assert.False(string.IsNullOrWhiteSpace(gated.Model.BookLockReason));
            Assert.False(gated.Model.Casting.IsEditable);
            Assert.False(gated.Model.CanEditReview);

            BookSnapshot book = gated.Workflow.ReadSnapshot();
            Assert.NotNull(book.Import);
            Assert.NotNull(book.Analysis);
            Assert.NotEmpty(book.Chapters);
            Assert.NotEmpty(book.Analysis.Characters);
            Assert.NotEmpty(book.Cast.RoleStates);
            Assert.Equal(book.Cast.Roles.Count, gated.Model.Casting.RoleRows.Count);
            Assert.Equal(roleRowCount, gated.Model.Casting.RoleRows.Count);
            Assert.Equal(reviewNames, gated.Model.ReviewRows.Select(row => row.ProposedName));
            CastRoleRowViewModel[] characters = [.. gated.Model.Casting.RoleRows.Where(row => row.IsCharacter)];
            Assert.NotEmpty(characters);
            Assert.All(characters, row => Assert.False(row.IsPreferenceEditable));
            Assert.All(characters, row => Assert.False(row.IsPreferenceResettable));
        }
        finally
        {
            await CancelAndSettleAsync(gated);
        }
    }

    private sealed record GatedConversion(
        BookWorkflow Workflow,
        MainWindowViewModel Model,
        TaskCompletionSource Entered,
        TaskCompletionSource Release);
}
