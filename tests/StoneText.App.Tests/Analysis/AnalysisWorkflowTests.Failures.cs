using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// Visible failures at the workflow seam, cancellation, and the view-model gates that keep a
/// completed attempt from being silently reused.
/// </summary>
public sealed partial class AnalysisWorkflowTests
{
    [Fact]
    public void Analysis_failure_is_visible_never_partial_and_requires_fresh_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-failure");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _, _) =>
        {
            using var jobObject = JobObject.CreateKillOnClose();
            var client = new BookNlpWorkerClient(jobObject);
            client.Run(new WorkerRunOptions
            {
                PythonExecutable = python,
                WorkerScript = Path.Combine(scripts, "fault_worker.py"),
                WorkerArguments = "--mode wrong-version",
                WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
                ChildEnvironment = job.ChildEnvironment,
                InputFile = job.InputFile,
                OutputDirectory = Path.GetDirectoryName(job.InputFile)!,
                ResultFile = job.ResultFile,
                ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
                HandshakeTimeout = TimeSpan.FromSeconds(60),
                TotalTimeout = TimeSpan.FromMinutes(5),
            }, token);
            throw new InvalidOperationException("unreachable: the wrong-version worker must fail");
        });
        workflow.Import(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        Assert.Equal(AnalysisFailureKind.VersionMismatch, failure.Kind);
        Assert.Null(workflow.ReadSnapshot().Analysis);
        Assert.False(File.Exists(workflow.ReadSnapshot().Import!.Tree.Analysis.ResultFile));
        // A retried analysis on the same conversion is refused as unclean, never as completed:
        // restart begins at import.
        AnalysisFailedException retried = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        Assert.Contains("did not complete cleanly", retried.Message, StringComparison.Ordinal);
        // A fresh import resets the analysis state with a fresh conversion identity.
        string freshId = "11111111-1111-1111-1111-111111111111";
        var reopened = BookWorkflowFixture.Open(dataRoot, () => freshId,
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress));
        reopened.Import(epub);
        reopened.SetChapterIncluded(reopened.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        Assert.Null(reopened.ReadSnapshot().Analysis);
        reopened.Analyze();
        Assert.Equal(2, reopened.ReadSnapshot().Analysis!.Characters.Count);
    }

    [Fact]
    public void Analyze_without_import_fails_visibly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-no-import");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = NewWorkflow(dataRoot);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
    }

    [Fact]
    public void Analysis_refuses_when_the_inclusion_operation_excludes_every_chapter()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-all-excluded");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        workflow.Import(epub);
        foreach (ChapterInclusion chapter in workflow.ReadSnapshot().Chapters)
            workflow.SetChapterIncluded(chapter, false);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());

        Assert.Equal("Nothing to analyze: no chapter is included.", failure.Message);
        Assert.DoesNotContain(workflow.ReadSnapshot().Chapters, chapter => chapter.Included);
    }

    [Fact]
    public void Cancellation_at_the_workflow_seam_is_visible_and_requires_fresh_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-cancel-seam");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _, _) =>
        {
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            throw new AnalysisFailedException("Analysis was cancelled; no result was committed.", AnalysisFailureKind.Cancelled);
        });
        workflow.Import(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        using var cancellation = new CancellationTokenSource();

        Task run = Task.Run(() => workflow.Analyze(cancellationToken: cancellation.Token));
        cancellation.Cancel();
        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => run.GetAwaiter().GetResult());

        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        Assert.Null(workflow.ReadSnapshot().Analysis);
        Assert.False(File.Exists(workflow.ReadSnapshot().Import!.Tree.Analysis.ResultFile));
        // The cancelled conversion keeps its one-attempt rule: a retry must fail visibly...
        AnalysisFailedException retry = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        Assert.Contains("fresh conversion identity", retry.Message, StringComparison.Ordinal);
        // ...and a fresh import restores a runnable analysis.
        var restarted = BookWorkflowFixture.Open(dataRoot, () => "11111111-1111-1111-1111-111111111111",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress));
        restarted.Import(epub);
        restarted.SetChapterIncluded(restarted.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        restarted.Analyze();
        Assert.Equal(2, restarted.ReadSnapshot().Analysis!.Characters.Count);
    }

    [Fact]
    public async Task Review_rows_reach_the_view_model_and_failures_surface()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot)) { PickEpubPath = () => epub };
        await model.ImportAsync();
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);

        await model.AnalyzeAsync();

        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal(2, model.ReviewRows[0].PassageCount);
        Assert.Equal(2, model.ReviewRows[0].Samples.Count);

        // A failing analysis surfaces through the visible-failure event, never as rows.
        string? visible = null;
        var failingWorkflow = BookWorkflowFixture.Open(dataRoot, () => "11111111-1111-1111-1111-111111111111", (job, token, _, _) =>
        {
            (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
            using var jobObject = JobObject.CreateKillOnClose();
            var client = new BookNlpWorkerClient(jobObject);
            client.Run(new WorkerRunOptions
            {
                PythonExecutable = python,
                WorkerScript = Path.Combine(scripts, "fault_worker.py"),
                WorkerArguments = "--mode malformed",
                WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
                ChildEnvironment = job.ChildEnvironment,
                InputFile = job.InputFile,
                OutputDirectory = Path.GetDirectoryName(job.InputFile)!,
                ResultFile = job.ResultFile,
                ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
            }, token);
            throw new InvalidOperationException("unreachable");
        });
        var failingModel = new MainWindowViewModel(failingWorkflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(failingWorkflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(failingWorkflow.DataRoot));
        failingModel.AnalysisFailed += message => visible = message;
        await failingModel.ImportPathAsync(epub);
        failingWorkflow.SetChapterIncluded(failingWorkflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        await failingModel.AnalyzeAsync();

        Assert.NotNull(visible);
        Assert.Empty(failingModel.ReviewRows);
        // The failed attempt spent the conversion's one analysis: the command gates until a
        // fresh import, so no repeat click can re-enter the workflow's already-ran guard.
        Assert.False(failingModel.AnalyzeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Analyze_command_gates_after_a_completed_attempt_until_fresh_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-gate");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        // A fresh conversion identity per import: the workflow must allow the retry only as a
        // new conversion, never on the spent one.
        var workflow = BookWorkflowFixture.Open(dataRoot, () => Guid.NewGuid().ToString("D"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot)) { PickEpubPath = () => epub };

        // No import yet: nothing to analyze.
        Assert.False(model.AnalyzeCommand.CanExecute(null));

        await model.ImportPathAsync(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        Assert.True(model.AnalyzeCommand.CanExecute(null));

        await model.AnalyzeAsync();

        // Success spends the attempt: the command gates and the review rows stay exactly as
        // produced, with no second worker run behind a repeat click.
        Assert.False(model.AnalyzeCommand.CanExecute(null));
        Assert.Equal(2, model.ReviewRows.Count);

        // A fresh import is the only reset: new conversion identity, review cleared, Analyze
        // runnable again. The fresh import's chapters start fully included, so the cover is
        // excluded again for the fixture's canned spans, and the second run completes with its
        // own gated end state.
        await model.ImportPathAsync(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        Assert.True(model.AnalyzeCommand.CanExecute(null));
        Assert.Empty(model.ReviewRows);
        await model.AnalyzeAsync();
        Assert.False(model.AnalyzeCommand.CanExecute(null));
        Assert.Equal(2, model.ReviewRows.Count);
    }

    [Fact]
    public async Task Cancel_command_surfaces_cancellation_and_settles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-cancel");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _, _) =>
        {
            while (!token.IsCancellationRequested)
                Thread.Sleep(10);
            throw new AnalysisFailedException("Analysis was cancelled; no result was committed.", AnalysisFailureKind.Cancelled);
        });
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot)) { PickEpubPath = () => epub };
        string? visible = null;
        model.AnalysisFailed += message => visible = message;
        int settled = 0;
        workflow.AnalysisSettled += () => settled++;
        await model.ImportPathAsync(epub);

        Task run = model.AnalyzeAsync();
        Assert.True(model.IsAnalyzing);
        Assert.True(model.CancelAnalysisCommand.CanExecute(null));
        model.CancelAnalysisCommand.Execute(null);
        await run;

        Assert.False(model.IsAnalyzing);
        Assert.False(model.CancelAnalysisCommand.CanExecute(null));
        Assert.Equal(1, settled);
        Assert.Contains("cancelled", visible ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Empty(model.ReviewRows);
    }

    [Fact]
    public async Task Cancelling_before_the_worker_task_starts_runs_the_workflow_cancellation_path()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-cancel-before-task");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        bool invoked = false;
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "00000000-0000-0000-0000-000000000000",
            (job, cancellation, _, _) =>
            {
                invoked = true;
                cancellation.ThrowIfCancellationRequested();
                return AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, null);
            });
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await model.ImportPathAsync(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        int settled = 0;
        workflow.AnalysisSettled += () => Interlocked.Increment(ref settled);
        bool cancelled = false;
        model.PropertyChanged += (_, change) =>
        {
            if (cancelled || change.PropertyName != nameof(MainWindowViewModel.IsAnalyzing) || !model.IsAnalyzing)
                return;
            cancelled = true;
            model.CancelAnalysisCommand.Execute(null);
        };

        await model.AnalyzeAsync();

        Assert.True(invoked);
        Assert.Equal(1, Volatile.Read(ref settled));
        Assert.True(workflow.ReadSnapshot().AnalysisAttempted);
        Assert.False(model.IsAnalyzing);
        Assert.False(model.AnalyzeCommand.CanExecute(null));
    }

    [Fact]
    public void A_completed_analysis_refuses_a_second_attempt_until_a_fresh_import_reopens_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-single-attempt");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        // Two imports need two conversion identities: the work tree of a spent identity is never
        // adopted by the next import.
        string[] conversionIds = ["00000000-0000-0000-0000-0000000000a1", "00000000-0000-0000-0000-0000000000a2"];
        int imports = 0;
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => conversionIds[imports++],
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress));
        workflow.Import(epub);
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        workflow.Analyze();
        Assert.True(workflow.ReadSnapshot().AnalysisAttempted);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());

        Assert.Contains(
            "completed; its review stays until a fresh import", failure.Message, StringComparison.Ordinal);
        Assert.Contains("import again for a fresh conversion identity.", failure.Message, StringComparison.Ordinal);
        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);

        workflow.Import(epub);
        Assert.False(workflow.ReadSnapshot().AnalysisAttempted);
    }
}
