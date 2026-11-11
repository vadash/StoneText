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
/// The four-screen shell at the ViewModel seam: one active screen at a time, one status line per
/// screen, the bottom line that carries only what the active screen does not, the lock mark the
/// rail shows, and the launch screen a recovery offer or a Start chooses.
/// </summary>
public sealed class ShellScreenTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static readonly Action<Action> MarshalInline = action => action();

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
            (_, _, _) => canned!,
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
        Assert.False(string.IsNullOrWhiteSpace(model.VoiceFixScreenStatus));
        Assert.False(string.IsNullOrWhiteSpace(model.CastingScreenStatus));
        Assert.Equal("Not started", model.ConversionScreenStatus);
        Assert.False(model.HasBookLock);
        Assert.Equal("", model.BookLockReason);
        // No provider is wired, so there is no unavailable provider to name; the footer stays
        // silent about provider state the picker bands own.
        Assert.DoesNotContain("Providers:", model.BottomStatusText);
        Assert.False(model.HasProviderProblem);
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
        Assert.Equal("No characters", model.ReviewScreenStatus);
        Assert.False(model.HasBookFailure);

        model.Rows[0].Included = false;

        Assert.Equal("1 of 2 chapters included", model.BookScreenStatus);
    }

    [Fact]
    public async Task Rail_commands_move_the_active_screen_and_the_bottom_line_follows()
    {
        GatedConversion gated = GatedModel(WorkPaths.NewCaseDirectory("shell-rail"));
        gated.Model.StartConversionCommand.Execute(null);
        await gated.Entered.Task.WaitAsync(Wait);
        try
        {
            Assert.Equal(AppScreen.Conversion, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsConversionActive);
            Assert.False(gated.Model.IsCastingActive);
            Assert.False(string.IsNullOrWhiteSpace(gated.Model.ConversionStageText));
            // Off Conversion the stage shows; on Conversion the screen itself owns it.
            Assert.Contains(gated.Model.Casting.ReadinessText, gated.Model.BottomStatusText);
            Assert.DoesNotContain(gated.Model.ConversionStageText, gated.Model.BottomStatusText);

            gated.Model.ShowCastingCommand.Execute(null);

            Assert.Equal(AppScreen.Casting, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsCastingActive);
            Assert.False(gated.Model.IsConversionActive);
            // Off Casting readiness shows; on Casting the screen itself owns it.
            Assert.DoesNotContain(gated.Model.Casting.ReadinessText, gated.Model.BottomStatusText);
            Assert.Contains(gated.Model.ConversionStageText, gated.Model.BottomStatusText);

            gated.Model.ShowReviewCommand.Execute(null);

            Assert.Equal(AppScreen.Review, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsReviewActive);
            Assert.Contains(gated.Model.Casting.ReadinessText, gated.Model.BottomStatusText);
            Assert.Contains(gated.Model.ConversionStageText, gated.Model.BottomStatusText);

            gated.Model.ShowBookCommand.Execute(null);

            Assert.Equal(AppScreen.Book, gated.Model.ActiveScreen);
            Assert.True(gated.Model.IsBookActive);
            Assert.False(gated.Model.IsReviewActive);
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
    public async Task The_bottom_line_names_the_failing_screen_and_never_healthy_providers()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shell-bottom");
        var workflow = BookWorkflowFixture.Open(NewDataRoot(caseDirectory));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        string textFile = Path.Combine(caseDirectory, "notes.txt");
        File.WriteAllText(textFile, "Plain text is not a book.");

        await model.DropAsync([textFile]);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.HasBookFailure);
        Assert.DoesNotContain("Providers:", model.BottomStatusText);
        Assert.DoesNotContain("Latest failure on Book", model.BottomStatusText);

        model.ShowReviewCommand.Execute(null);

        Assert.Contains("Latest failure on Book: Drop an EPUB file; other files cannot be imported.", model.BottomStatusText);
        Assert.DoesNotContain("Providers:", model.BottomStatusText);

        model.ShowBookCommand.Execute(null);

        Assert.DoesNotContain("Latest failure on Book", model.BottomStatusText);
        Assert.DoesNotContain("Drop an EPUB file; other files cannot be imported.", model.BottomStatusText);
    }

    [Fact]
    public void The_bottom_line_is_empty_while_every_provider_is_available()
    {
        var workflow = BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("shell-footer-silent")));
        var provider = ScriptedProviderDescriptions.OfflineCastingProvider();
        var model = new MainWindowViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        // On Casting the screen owns readiness, no catalog pass runs yet, and the provider is
        // healthy: nothing is left for the strip to say.
        model.ShowCastingCommand.Execute(null);

        Assert.True(model.IsCastingActive);
        Assert.False(model.HasProviderProblem);
        Assert.Equal("", model.BottomStatusText);
    }

    [Fact]
    public void The_bottom_line_names_an_unavailable_provider_and_its_reason()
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

        model.ShowCastingCommand.Execute(null);

        Assert.True(model.HasProviderProblem);
        Assert.Contains("Edge unavailable: the Edge worker script is missing: edge_worker.py", model.BottomStatusText, StringComparison.Ordinal);
        // The healthy provider stays out: its band already names it.
        Assert.DoesNotContain("Phonon", model.BottomStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("Providers:", model.BottomStatusText, StringComparison.Ordinal);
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
