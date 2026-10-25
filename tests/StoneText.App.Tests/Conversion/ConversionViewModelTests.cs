using System.Reflection;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The Start-converting screen at the ViewModel seam over the real workflow and the scripted
/// speech provider: the command gates on import, analysis, and a complete cast; running it
/// synthesizes every planned chunk into real files and locks the book; the status, progress,
/// failure, and lock notice say exactly what happened; a failed or cancelled attempt keeps its
/// committed chunks and offers no recovery control.
/// </summary>
public sealed class ConversionViewModelTests
{
    private static void MarshalInline(Action action) => action();

    private static (BookWorkflow Workflow, MainWindowViewModel Model, ScriptedProvider Provider) ReadyModel(
        string caseDirectory,
        Func<EdgeSynthesisRequest, EdgeSynthesisSettings, CancellationToken, EdgeSynthesisResult>? synthesize = null,
        int requestedConcurrency = 2,
        bool assignVoices = true,
        EdgeCatalogResult? catalog = null)
    {
        var provider = new ScriptedProvider(
            catalog ?? ReadyWorkflow.Catalog(),
            synthesize ?? ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: requestedConcurrency, assignVoices: assignVoices);
        var model = new MainWindowViewModel(ready.Workflow, provider, MarshalInline);
        return (ready.Workflow, model, provider);
    }

    private static string NativeDirectory(BookWorkflow workflow) =>
        Path.Combine(workflow.CurrentImport!.WorkRoot, "native");

    [Fact]
    public void Start_converting_requires_an_import_an_analysis_and_a_complete_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-gate");
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider provider) =
            ReadyModel(caseDirectory, assignVoices: false);

        Assert.NotNull(workflow.CurrentImport);
        Assert.NotNull(workflow.CurrentAnalysis);
        Assert.False(workflow.Readiness.Complete);
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.False(model.IsConverting);
        Assert.False(model.IsBookLocked);
        Assert.Equal("", model.ConversionStageText);

        ReadyWorkflow.AssignEveryRole(workflow);

        Assert.True(workflow.Readiness.Complete);
        Assert.True(model.StartConversionCommand.CanExecute(null));
        Assert.False(model.IsBookLocked);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task Start_converting_does_not_run_while_analysis_is_in_flight()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-analyzing");
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider provider) = ReadyModel(caseDirectory);

        using (workflow.BeginAnalysisRun())
        {
            Assert.False(model.StartConversionCommand.CanExecute(null));
            await model.StartConversionAsync();
        }

        Assert.False(workflow.IsConversionStarted);
        Assert.Equal(ConversionPhase.Idle, workflow.ConversionStatus.Phase);
        Assert.Empty(provider.Requests);
        Assert.False(File.Exists(Path.Combine(workflow.CurrentImport!.WorkRoot, "snapshot.json")));
    }

    [Fact]
    public async Task Starting_a_conversion_synthesizes_every_chunk_and_locks_the_book()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-complete");
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider provider) = ReadyModel(
            caseDirectory,
            catalog: ConversionTestSupport.CatalogFor(
                ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice, "voice-spare"));
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;
        CastRole character = workflow.CastRoles.Single(role => role.Kind == CastRoleKind.Character);
        VoiceReference chosenVoice = workflow.Assignment(character)!.Voice;

        await model.StartConversionAsync();

        ConversionStatus status = workflow.ConversionStatus;
        Assert.Equal(ConversionPhase.SynthesisComplete, status.Phase);
        Assert.Equal(8, status.TotalChunks);
        Assert.Equal(8, status.CompletedChunks);
        Assert.Equal(8, provider.Requests.Count);
        Assert.Equal(
            "Speech synthesis complete: 8 of 8 chunks committed. The book has not been exported or finalized.",
            model.ConversionStageText);
        Assert.Equal(100, model.ConversionProgressPercent);
        Assert.Equal("", model.ConversionFailureText);
        Assert.Empty(failures);
        Assert.False(model.IsConverting);
        Assert.False(model.CancelConversionCommand.CanExecute(null));
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.True(model.IsBookLocked);
        Assert.Equal(
            "A conversion is unfinished; casting, previews, and starting another book are unavailable. "
            + "Recovery is not part of this build.",
            model.ConversionLockedText);
        Assert.Equal(8, Directory.GetFiles(NativeDirectory(workflow), "*.mp3").Length);

        // The lock gates every book and cast command. The rows are the analysis rows, because
        // this seam drives the workflow directly instead of the import/analyze VM path.
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.False(model.AnalyzeCommand.CanExecute(null));
        CharacterReview tom = workflow.CurrentAnalysis!.Characters[0];
        var reviewSelection = new List<CharacterReviewRowViewModel>
        {
            new(tom, 1),
            new(tom, 2),
        };
        Assert.False(model.RenameCommand.CanExecute(reviewSelection.Take(1).ToList()));
        Assert.False(model.MergeCommand.CanExecute(reviewSelection));
        Assert.False(model.Casting.RefreshCommand.CanExecute(null));
        Assert.False(model.Casting.AutoCastCommand.CanExecute(null));
        Assert.False(model.Casting.RecastCommand.CanExecute(null));
        Assert.False(model.Casting.IsEditable);

        // A click through the picker, a preference edit, and a preview change nothing and never
        // reach the provider: the checkpoint froze the cast.
        CastingViewModel casting = model.Casting;
        CastRoleRowViewModel characterRow = casting.RoleRows.Single(row => row.Kind == CastRoleKind.Character);
        casting.SelectedRoleRow = characterRow;
        CastingRowViewModel offered = casting.Rows.First(row => row.IsSelectable && !row.IsCurrentChoice);
        int requestsBefore = provider.Requests.Count;
        AnalysisResult analysisBefore = workflow.CurrentAnalysis!;
        casting.SelectedRow = offered;
        casting.SelectedRoleRow!.Preference = CastingPreference.Male;
        await casting.PreviewAsync(offered);

        Assert.Equal(chosenVoice, workflow.Assignment(character)!.Voice);
        Assert.Equal(requestsBefore, provider.Requests.Count);
        Assert.Same(analysisBefore, workflow.CurrentAnalysis);
        Assert.Equal(
            CastingPreference.Unrestricted,
            workflow.CastRoles.Single(role => role.Kind == CastRoleKind.Character).Preference);
        Assert.Empty(Directory.GetFiles(Path.Combine(workflow.CurrentImport!.WorkRoot, "preview"), "*", SearchOption.AllDirectories));

        // The direct paths refuse too: import and analysis return without touching the book.
        ImportResult? imported = workflow.CurrentImport;
        AnalysisResult? analysis = workflow.CurrentAnalysis;
        await model.ImportPathAsync(Path.Combine(caseDirectory, "never.epub"));
        await model.AnalyzeAsync();
        Assert.Same(imported, workflow.CurrentImport);
        Assert.Same(analysis, workflow.CurrentAnalysis);
    }

    [Fact]
    public async Task A_synthesis_failure_names_the_chunk_and_keeps_the_committed_chunks()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-failure");
        int calls = 0;
        (BookWorkflow workflow, MainWindowViewModel model, _) = ReadyModel(
            caseDirectory,
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 3)
                    throw new EdgeFailedException(
                        "The service returned no audio.", EdgeFailureKind.WorkerReported, TtsFailureCategory.Synthesis);
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
            },
            requestedConcurrency: 1);
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        await model.StartConversionAsync();

        ConversionStatus status = workflow.ConversionStatus;
        Assert.Equal(ConversionPhase.Failed, status.Phase);
        Assert.True(workflow.IsConversionStarted);
        Assert.Equal(2, status.CompletedChunks);
        SynthesisChunk failingChunk = SynthesisChunkPlanner
            .Plan(workflow.GetIncludedChapters(), workflow.CurrentAnalysis!, EdgeProvider.ChunkLimitCharacters)[2];
        Assert.Equal(failingChunk.Index, status.Failure!.ChunkIndex);
        Assert.Equal(failingChunk.ChunkId, status.Failure.ChunkId);
        Assert.Equal(failingChunk.Role, status.Failure.Role);

        string message = Assert.Single(failures);
        Assert.Equal(model.ConversionFailureText, message);
        Assert.Contains("chunk-000002", message, StringComparison.Ordinal);
        Assert.Contains("index 2", message, StringComparison.Ordinal);
        Assert.Contains($"role {failingChunk.Role}", message, StringComparison.Ordinal);
        Assert.Contains("The service returned no audio.", message, StringComparison.Ordinal);
        Assert.Contains("failed", model.ConversionStageText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unfinished", model.ConversionStageText, StringComparison.Ordinal);
        Assert.DoesNotContain("exported", model.ConversionStageText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("finalized", model.ConversionStageText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("synthesis complete", model.ConversionStageText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(25, model.ConversionProgressPercent);

        // The two chunks that committed before the failure stay on disk, and the failing chunk
        // committed nothing.
        Assert.Equal(2, Directory.GetFiles(NativeDirectory(workflow), "*.mp3").Length);
        Assert.Equal(2, Directory.GetFiles(NativeDirectory(workflow), "*.json").Length);
        Assert.False(File.Exists(Path.Combine(NativeDirectory(workflow), "chunk-000002.mp3")));
        Assert.False(File.Exists(Path.Combine(NativeDirectory(workflow), "chunk-000002.json")));
    }

    [Fact]
    public async Task Cancelling_a_blocked_synthesis_keeps_the_committed_chunks_and_stays_unfinished()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-cancel");
        int calls = 0;
        var enteredSecondRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (BookWorkflow workflow, MainWindowViewModel model, _) = ReadyModel(
            caseDirectory,
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
                enteredSecondRequest.TrySetResult();
                cancellation.WaitHandle.WaitOne();
                cancellation.ThrowIfCancellationRequested();
                throw new InvalidOperationException("A cancelled request never completes.");
            },
            requestedConcurrency: 1);
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        Task run = model.StartConversionAsync();
        await enteredSecondRequest.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(model.IsConverting);
        Assert.True(model.IsBookLocked);
        Assert.Contains("synthesis request(s) in parallel", model.ConversionStageText, StringComparison.Ordinal);
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.True(model.CancelConversionCommand.CanExecute(null));

        model.CancelConversionCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        ConversionStatus status = workflow.ConversionStatus;
        Assert.Equal(ConversionPhase.Cancelled, status.Phase);
        Assert.True(workflow.IsConversionStarted);
        Assert.Equal(1, status.CompletedChunks);
        Assert.Equal(8, status.TotalChunks);
        Assert.False(model.IsConverting);
        Assert.False(model.CancelConversionCommand.CanExecute(null));
        Assert.True(model.IsBookLocked);
        Assert.Contains(
            "Conversion cancelled: 1 of 8 chunks committed; the conversion is unfinished.",
            model.ConversionStageText,
            StringComparison.Ordinal);
        Assert.Equal("", model.ConversionFailureText);
        Assert.Empty(failures);
        Assert.Single(Directory.GetFiles(NativeDirectory(workflow), "*.mp3"));
    }

    [Fact]
    public async Task The_stage_line_names_the_capped_concurrency_while_synthesizing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-capped");
        int calls = 0;
        var bothRequestsEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (BookWorkflow workflow, MainWindowViewModel model, _) = ReadyModel(
            caseDirectory,
            (_, _, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                    bothRequestsEntered.TrySetResult();
                cancellation.WaitHandle.WaitOne();
                cancellation.ThrowIfCancellationRequested();
                throw new InvalidOperationException("A cancelled request never completes.");
            },
            requestedConcurrency: 5);

        Task run = model.StartConversionAsync();
        await bothRequestsEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(5, workflow.ConversionStatus.RequestedConcurrency);
        Assert.Contains(
            "2 synthesis request(s) in parallel (configured 5, capped at 2).",
            model.ConversionStageText,
            StringComparison.Ordinal);

        model.CancelConversionCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void The_screen_offers_no_recovery_control_and_no_view_model_recovery_command()
    {
        string xaml = File.ReadAllText(Path.Combine(WorkPaths.RepoRoot, "src", "StoneText.App", "MainWindow.xaml"));

        Assert.DoesNotContain("Resume", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Discard", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("StartConvertingButton", xaml, StringComparison.Ordinal);
        Assert.Contains("CancelConversionButton", xaml, StringComparison.Ordinal);
        Assert.Contains("ConversionProgressBar", xaml, StringComparison.Ordinal);
        Assert.Contains("ConversionStatus", xaml, StringComparison.Ordinal);
        Assert.Contains("ConversionFailure", xaml, StringComparison.Ordinal);
        Assert.Contains("ConversionLockedNotice", xaml, StringComparison.Ordinal);
        Assert.Contains("{Binding IsBookLocked", xaml, StringComparison.Ordinal);

        PropertyInfo[] properties = typeof(MainWindowViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.DoesNotContain(properties, property =>
            property.Name.Contains("Resume", StringComparison.OrdinalIgnoreCase)
            || property.Name.Contains("Discard", StringComparison.OrdinalIgnoreCase));
    }
}
