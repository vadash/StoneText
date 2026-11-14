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
/// The review-edit commands — rename and merge — driven by their selection parameter in the
/// view model.
/// </summary>
public sealed partial class AnalysisWorkflowTests
{
    private static async Task<(BookWorkflow Workflow, MainWindowViewModel Model)> AnalyzedReviewModelAsync(
        string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AnalysisFixtures.MergeEpub(caseDirectory, "review.epub");
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "88888888-8888-8888-8888-888888888888",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot)) { PickEpubPath = () => epub };
        await model.ImportAsync();
        await model.AnalyzeAsync();
        return (workflow, model);
    }

    [Fact]
    public async Task Rename_command_applies_the_proposed_name_and_keeps_the_attribution()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-rename");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot)) { PickEpubPath = () => epub };
        await model.ImportAsync();
        workflow.SetChapterIncluded(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        await model.AnalyzeAsync();

        CharacterReviewRowViewModel row = model.ReviewRows[0];
        row.ProposedName = "Uncle Tom";
        string[] aliasesBefore = model.ReviewRows.Select(review => review.Aliases).ToArray();
        model.RenameCommand.Execute(new[] { row });

        // Only the display name moved. The pure CharacterReviewTests own the full rename
        // contract, so this asserts the visible row surface: the stable identity, count, and
        // aliases keep their ranked places while the name changes.
        CharacterReview tom = workflow.ReadSnapshot().Analysis!.Characters.Single(character => character.CharacterId == "0");
        Assert.Equal("Uncle Tom", tom.DisplayName);
        Assert.Equal(
            [(1, "0", "Uncle Tom", 2), (2, "1", "Anna", 2)],
            model.ReviewRows.Select(review => (review.Rank, review.CharacterId, review.Name, review.PassageCount)).ToArray());
        Assert.Equal(aliasesBefore, model.ReviewRows.Select(review => review.Aliases).ToArray());
        // The rebuilt review re-syncs the proposed name, and rename gates until a selection
        // arrives again as the command parameter.
        Assert.Equal("Uncle Tom", model.ReviewRows[0].ProposedName);
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.RenameCommand.CanExecute(Array.Empty<CharacterReviewRowViewModel>()));
    }

    [Fact]
    public async Task Merge_command_combines_the_selected_rows_into_one_ranked_review_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-merge");
        var (workflow, model) = await AnalyzedReviewModelAsync(caseDirectory);
        Assert.Equal(
            ["Tom", "Anna", "Annamary"],
            model.ReviewRows.Select(review => review.Name).ToArray());

        model.MergeCommand.Execute(new[] { model.ReviewRows[1], model.ReviewRows[2] });

        // Exactly the two selected characters merged: the stable smaller identity survives,
        // the merged row outranks Tom on the summed count, and the row carries the merge
        // membership. The recount and alias-union contract is owned by the pure
        // CharacterReviewTests; these are the same facts read off the user-visible rows.
        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal(
            [(1, "12", "Anna", 4, "Annette, Mary Ann"), (2, "3", "Tom", 2, "Tommy")],
            model.ReviewRows.Select(review => (review.Rank, review.CharacterId, review.Name, review.PassageCount, review.Aliases)).ToArray());
        Assert.Equal(["12", "15"], model.ReviewRows[0].OriginalIds);
        Assert.Equal(["3"], model.ReviewRows[1].OriginalIds);
        // The rebuild leaves no selection behind, so both edit commands gate again.
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Rename_and_merge_commands_follow_selection_and_gate_every_unavailable_state()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-edit-gates");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "99999999-9999-9999-9999-999999999999",
            (job, token, _, _) =>
            {
                while (!token.IsCancellationRequested)
                    Thread.Sleep(10);
                throw new AnalysisFailedException("Analysis was cancelled; no result was committed.", AnalysisFailureKind.Cancelled);
            });
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot)) { PickEpubPath = () => epub };

        // Unanalysed: no import, then a live import — neither offers review rows to edit.
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));
        await model.ImportPathAsync(epub);
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));

        // Busy: while the worker runs, row edits gate like every other command.
        Task run = model.AnalyzeAsync();
        Assert.True(model.IsAnalyzing);
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));
        model.CancelAnalysisCommand.Execute(null);
        await run;
        Assert.Empty(model.ReviewRows);
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));

        // Failed: the visible failure leaves no partial review to edit.
        var failingWorkflow = BookWorkflowFixture.Open(dataRoot, () => "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", (job, token, _, _) =>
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
        string? visible = null;
        failingModel.AnalysisFailed += message => visible = message;
        await failingModel.ImportPathAsync(epub);
        failingWorkflow.SetChapterIncluded(failingWorkflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        await failingModel.AnalyzeAsync();
        Assert.NotNull(visible);
        Assert.Empty(failingModel.ReviewRows);
        Assert.False(failingModel.RenameCommand.CanExecute(null));
        Assert.False(failingModel.MergeCommand.CanExecute(null));

        // Completed: availability follows the selection rules carried by the command parameter —
        // rename needs exactly one selected row, merge needs two or more.
        var doneWorkflow = BookWorkflowFixture.Open(dataRoot, () => "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output", job, cancellation, progress));
        var doneModel = new MainWindowViewModel(doneWorkflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(doneWorkflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(doneWorkflow.DataRoot)) { PickEpubPath = () => epub };
        await doneModel.ImportPathAsync(epub);
        doneWorkflow.SetChapterIncluded(doneWorkflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 1), false);
        await doneModel.AnalyzeAsync();
        Assert.Equal(2, doneModel.ReviewRows.Count);
        Assert.False(doneModel.RenameCommand.CanExecute(null));
        Assert.False(doneModel.MergeCommand.CanExecute(null));
        CharacterReviewRowViewModel[] firstOnly = [doneModel.ReviewRows[0]];
        Assert.True(doneModel.RenameCommand.CanExecute(firstOnly));
        Assert.False(doneModel.MergeCommand.CanExecute(firstOnly));
        CharacterReviewRowViewModel[] both = [doneModel.ReviewRows[0], doneModel.ReviewRows[1]];
        Assert.False(doneModel.RenameCommand.CanExecute(both));
        Assert.True(doneModel.MergeCommand.CanExecute(both));
    }

    [Fact]
    public async Task Stage_merge_prompts_without_changing_rows_and_confirm_merges_the_stored_ids_once()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-merge-staging");
        var (workflow, model) = await AnalyzedReviewModelAsync(caseDirectory);
        CharacterReviewRowViewModel[] selection = [model.ReviewRows[1], model.ReviewRows[2]];

        model.StageMergeCommand.Execute(selection);

        // Staging captures the selection and asks; the rows, the analysis, and the cast stand.
        Assert.True(model.IsMergeStaged);
        Assert.Equal("Merge 2 characters? A merged row cannot be split apart.", model.MergePromptText);
        Assert.Equal(["Tom", "Anna", "Annamary"], model.ReviewRows.Select(review => review.Name).ToArray());
        Assert.Equal(3, workflow.ReadSnapshot().Analysis!.Characters.Count);

        model.ConfirmMergeCommand.Execute(null);

        Assert.False(model.IsMergeStaged);
        Assert.Equal("", model.MergePromptText);
        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal(["12", "15"], model.ReviewRows[0].OriginalIds);
        Assert.Equal(2, workflow.ReadSnapshot().Analysis!.Characters.Count);

        // Confirming again has nothing staged left to merge.
        model.ConfirmMergeCommand.Execute(null);
        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal(2, workflow.ReadSnapshot().Analysis!.Characters.Count);
    }

    [Fact]
    public async Task Dismiss_merge_keeps_the_rows_and_leaving_review_clears_the_prompt()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-merge-dismiss");
        var (workflow, model) = await AnalyzedReviewModelAsync(caseDirectory);
        CharacterReviewRowViewModel[] selection = [model.ReviewRows[1], model.ReviewRows[2]];

        // Leaving Review drops whatever was staged there.
        model.ShowReviewCommand.Execute(null);
        model.StageMergeCommand.Execute(selection);
        Assert.True(model.IsMergeStaged);
        model.ShowBookCommand.Execute(null);
        Assert.False(model.IsMergeStaged);
        Assert.Equal("", model.MergePromptText);

        // Dismissing the prompt keeps every row and the analysis exactly as they stand.
        model.ShowReviewCommand.Execute(null);
        model.StageMergeCommand.Execute(selection);
        Assert.True(model.ConfirmMergeCommand.CanExecute(null));
        model.DismissMergeCommand.Execute(null);

        Assert.False(model.IsMergeStaged);
        Assert.Equal("", model.MergePromptText);
        Assert.False(model.ConfirmMergeCommand.CanExecute(null));
        Assert.Equal(["Tom", "Anna", "Annamary"], model.ReviewRows.Select(review => review.Name).ToArray());
        Assert.Equal(3, workflow.ReadSnapshot().Analysis!.Characters.Count);
    }
}
