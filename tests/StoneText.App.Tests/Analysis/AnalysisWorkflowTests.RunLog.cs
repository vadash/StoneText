using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The analysis run log at the view-model seam: worker progress accumulates as distinct
/// percent-plus-phase lines, capped per run and cleared when a new run starts.
/// </summary>
public sealed partial class AnalysisWorkflowTests
{
    private const string RunLogResultJson =
        """{"characters":[{"character_id":"7","display_name":"Tom","passage_count":1}]}""";

    /// <summary>
    /// Runs the callback inline on the reporting thread, mirroring the production UI-thread
    /// delivery order that Progress{T} gives the view model.
    /// </summary>
    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private static async Task AnalyzeWithOrderedProgressAsync(MainWindowViewModel model)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        try
        {
            await model.AnalyzeAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task Analysis_progress_accumulates_distinct_consecutive_log_lines()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-run-log");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => "22222222-2222-2222-2222-222222222222",
            (job, cancellation, progress) =>
            {
                progress?.Report(new WorkerProtocol.AnalysisProgress(10, "extract 1/3"));
                progress?.Report(new WorkerProtocol.AnalysisProgress(26, "extract 2/3"));
                progress?.Report(new WorkerProtocol.AnalysisProgress(26, "extract 2/3"));
                progress?.Report(new WorkerProtocol.AnalysisProgress(40, "merge votes"));
                progress?.Report(new WorkerProtocol.AnalysisProgress(70, "assign 1/2"));
                progress?.Report(new WorkerProtocol.AnalysisProgress(90, "assign 2/2"));
                return AnalysisResult.FromJson(RunLogResultJson, "run-log");
            });
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot))
        {
            PickEpubPath = () => epub,
        };
        await model.ImportAsync();

        Assert.Empty(model.AnalysisLogLines);

        await AnalyzeWithOrderedProgressAsync(model);

        Assert.Equal(
            [
                "0% — starting worker",
                "10% — extract 1/3",
                "26% — extract 2/3",
                "40% — merge votes",
                "70% — assign 1/2",
                "90% — assign 2/2",
            ],
            model.AnalysisLogLines);
    }

    [Fact]
    public async Task Analysis_log_caps_at_fifty_lines_and_clears_on_a_new_run()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-run-log-cap");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        int runs = 0;
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            (job, cancellation, progress) =>
            {
                runs++;
                if (runs == 1)
                {
                    for (int i = 0; i < 60; i++)
                        progress?.Report(new WorkerProtocol.AnalysisProgress(i, $"run {runs} phase {i}"));
                }
                else
                {
                    progress?.Report(new WorkerProtocol.AnalysisProgress(50, $"run {runs} extract 1/2"));
                    progress?.Report(new WorkerProtocol.AnalysisProgress(90, $"run {runs} assign 2/2"));
                }
                return AnalysisResult.FromJson(RunLogResultJson, "run-log");
            });
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot))
        {
            PickEpubPath = () => epub,
        };
        await model.ImportAsync();

        await AnalyzeWithOrderedProgressAsync(model);

        Assert.Equal(50, model.AnalysisLogLines.Count);
        Assert.Equal("10% — run 1 phase 10", model.AnalysisLogLines[0]);
        Assert.Equal("59% — run 1 phase 59", model.AnalysisLogLines.Last());

        await model.ImportPathAsync(epub);
        await AnalyzeWithOrderedProgressAsync(model);

        Assert.Equal(
            [
                "0% — starting worker",
                "50% — run 2 extract 1/2",
                "90% — run 2 assign 2/2",
            ],
            model.AnalysisLogLines);
    }
}
