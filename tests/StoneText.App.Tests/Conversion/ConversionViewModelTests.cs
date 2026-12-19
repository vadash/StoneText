using System.Reflection;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The Start-converting screen at the ViewModel seam over the real workflow and the scripted
/// speech provider: the command gates on import, analysis, and a complete cast; running it
/// synthesizes every planned chunk into real files and locks the book; the status, progress,
/// failure, and lock notice say exactly what happened; a failed or cancelled attempt keeps its
/// committed chunks and offers no recovery control.
/// </summary>
public sealed partial class ConversionViewModelTests
{
    private static void MarshalInline(Action action) => action();

    private static (BookWorkflow Workflow, MainWindowViewModel Model, ScriptedProvider Provider) ReadyModel(
        string caseDirectory,
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult>? synthesize = null,
        int requestedConcurrency = 2,
        bool assignVoices = true,
        TtsCatalogResult? catalog = null,
        TtsProviderDescription? description = null,
        IReadOnlyList<ITtsProvider>? extraProviders = null,
        Func<TimeSpan, CancellationToken, Task>? retryDelay = null,
        Func<DateTimeOffset>? clock = null,
        ISampleDecoder? sampleDecoder = null,
        string voiceProvider = EdgeProvider.ProviderId)
    {
        var provider = new ScriptedProvider(
            catalog ?? ReadyWorkflow.Catalog(),
            synthesize ?? ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2),
            description);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: requestedConcurrency,
            assignVoices: assignVoices,
            extraProviders: extraProviders,
            retryDelay: retryDelay,
            clock: clock,
            voiceProvider: voiceProvider,
            sampleDecoder: sampleDecoder);
        var model = new MainWindowViewModel(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));
        return (ready.Workflow, model, provider);
    }

    private static string NativeDirectory(BookWorkflow workflow) =>
        workflow.ReadSnapshot().Import!.Tree.Native;

    [Fact]
    public void Start_converting_requires_an_import_an_analysis_and_a_complete_cast()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-gate");
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider provider) =
            ReadyModel(caseDirectory, assignVoices: false);

        Assert.NotNull(workflow.ReadSnapshot().Import);
        Assert.NotNull(workflow.ReadSnapshot().Analysis);
        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.False(model.IsConverting);
        Assert.False(model.IsBookLocked);
        Assert.Equal("", model.Activity.StateText);

        ReadyWorkflow.AssignEveryRole(workflow);

        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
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

        Assert.False(workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Equal(ConversionPhase.Idle, workflow.ReadSnapshot().Conversion.Phase);
        Assert.Empty(provider.Requests);
        Assert.False(File.Exists(workflow.ReadSnapshot().Import!.Tree.Snapshot));
    }

    [Fact]
    public async Task Starting_a_conversion_synthesizes_every_chunk_and_completes_the_book()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-complete");
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider provider) = ReadyModel(
            caseDirectory,
            catalog: ConversionTestSupport.CatalogFor(
                ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice, "voice-spare"));
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;
        string workRoot = workflow.ReadSnapshot().Import!.Tree.Root;

        await model.StartConversionAsync();

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(10, status.TotalChunks);
        Assert.Equal(10, status.CompletedChunks);
        Assert.Equal(2, status.CompletedParts);
        Assert.Equal(10, provider.Requests.Count);
        Assert.Equal(
            "Book complete: 2 of 2 chapter parts and both metadata copies saved. "
            + "The working data was removed; import an EPUB to start another book.",
            status.StageText);
        Assert.Equal("", model.Activity.StateText);
        Assert.False(model.Activity.HasProgress);
        Assert.Equal("", model.ConversionFailureText);
        Assert.Empty(failures);
        Assert.False(model.IsConverting);
        Assert.False(model.CancelConversionCommand.CanExecute(null));

        // A completed book is not locked: the tree is gone, no offer exists, and a fresh import is
        // the only way to start another book.
        Assert.False(model.IsBookLocked);
        Assert.False(model.IsRecoveryOffered);
        Assert.Equal("", model.ConversionLockedText);
        Assert.True(model.ImportCommand.CanExecute(null));
        Assert.False(workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Null(workflow.ReadSnapshot().Import);
        Assert.False(Directory.Exists(workRoot));
        Assert.False(Directory.Exists(ConversionWorkTree.Open(workRoot).Native));
    }

    [Fact]
    public async Task An_unfinished_conversion_locks_every_book_and_cast_command()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-locked");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        // The workflow seam restores the cast from the snapshot only on resume, so drive one
        // resume far enough to have the book and cast live, then cancel it.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockedProvider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, CancellationToken.None);
        });
        BookWorkflow locked = ReadyWorkflow.Open(ready.DataRoot, lockedProvider, requestedConcurrency: 1);
        var lockedModel = new MainWindowViewModel(locked, new TtsProviderRegistry(lockedProvider), MarshalInline, TestSettings.For(locked.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(locked.DataRoot));
        Task run = lockedModel.ResumeConversionAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(lockedModel.IsConverting);
        Assert.True(lockedModel.IsBookLocked);
        Assert.False(lockedModel.ImportCommand.CanExecute(null));
        Assert.False(lockedModel.AnalyzeCommand.CanExecute(null));
        Assert.False(lockedModel.Casting.RefreshCommand.CanExecute(null));
        Assert.False(lockedModel.Casting.RandomizeCommand.CanExecute(null));
        Assert.False(lockedModel.Casting.IsEditable);
        Assert.False(lockedModel.StartConversionCommand.CanExecute(null));
        Assert.False(lockedModel.ResumeConversionCommand.CanExecute(null));
        Assert.False(lockedModel.DiscardConversionCommand.CanExecute(null));

        lockedModel.CancelConversionCommand.Execute(null);
        release.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ConversionPhase.Cancelled, locked.ReadSnapshot().Conversion.Phase);
        Assert.True(lockedModel.IsBookLocked);
        Assert.True(lockedModel.IsRecoveryOffered);
        Assert.True(lockedModel.ResumeConversionCommand.CanExecute(null));
        Assert.True(lockedModel.DiscardConversionCommand.CanExecute(null));
        Assert.False(lockedModel.ImportCommand.CanExecute(null));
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
                // A refused request is the failure that still stops the run: an online failure the
                // service might repeat is retried and then covered by the role's fallback voice.
                if (Interlocked.Increment(ref calls) == 3)
                    throw new TtsFailedException(
                        "The service rejected the request.", TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
            },
            requestedConcurrency: 1,
            description: ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        await model.StartConversionAsync();

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Failed, status.Phase);
        Assert.True(workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Equal(2, status.CompletedChunks);
        SynthesisChunk failingChunk = SynthesisChunkPlanner
            .Plan(workflow.ReadSnapshot().Import!.IncludedChapters, workflow.ReadSnapshot().Analysis!, EdgeProvider.ChunkLimitCharacters)[2];
        Assert.Equal(failingChunk.Index, status.Failure!.ChunkIndex);
        Assert.Equal(failingChunk.ChunkId, status.Failure.ChunkId);
        Assert.Equal(failingChunk.Role, status.Failure.Role);

        string message = Assert.Single(failures);
        Assert.Equal(model.ConversionFailureText, message);
        Assert.Contains("chunk-000002", message, StringComparison.Ordinal);
        Assert.Contains("index 2", message, StringComparison.Ordinal);
        Assert.Contains($"role {failingChunk.Role}", message, StringComparison.Ordinal);
        Assert.Contains("The service rejected the request.", message, StringComparison.Ordinal);
        Assert.Contains("failed", status.StageText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unfinished", status.StageText, StringComparison.Ordinal);
        Assert.DoesNotContain("exported", status.StageText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("finalized", status.StageText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("synthesis complete", status.StageText, StringComparison.OrdinalIgnoreCase);
        // The settled dock shows no live state and no track; the run's counts stay in the status.
        Assert.Equal("", model.Activity.StateText);
        Assert.False(model.Activity.HasProgress);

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
            requestedConcurrency: 1,
            description: ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        Task run = model.StartConversionAsync();
        await enteredSecondRequest.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(model.IsConverting);
        Assert.True(model.IsBookLocked);
        ConversionStatus live = workflow.ReadSnapshot().Conversion;
        Assert.Contains(
            "up to 2 requests in parallel (online 1, CPU 1, GPU 0)",
            live.StageText,
            StringComparison.Ordinal);
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.True(model.CancelConversionCommand.CanExecute(null));

        model.CancelConversionCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Cancelled, status.Phase);
        Assert.True(workflow.ReadSnapshot().ConversionCheckpointed);
        Assert.Equal(1, status.CompletedChunks);
        Assert.Equal(10, status.TotalChunks);
        Assert.False(model.IsConverting);
        Assert.False(model.CancelConversionCommand.CanExecute(null));
        Assert.True(model.IsBookLocked);
        Assert.Contains(
            "Conversion cancelled: 1 of 10 chunks committed; the conversion is unfinished.",
            status.StageText,
            StringComparison.Ordinal);
        Assert.Equal("", model.ConversionFailureText);
        Assert.Empty(failures);
        Assert.Single(Directory.GetFiles(NativeDirectory(workflow), "*.mp3"));
    }

    [Fact]
    public async Task The_stage_line_names_the_group_widths_while_synthesizing()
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

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        // Two groups participate: the online group every speaking role synthesizes through and
        // the CPU group the fixed fallback rows hold. The line names each group's largest width.
        Assert.Equal(ScriptedProviderDescriptions.Edge.UsableConcurrency, status.Widths.Online);
        Assert.Equal(ScriptedProviderDescriptions.Wav.UsableConcurrency, status.Widths.Cpu);
        Assert.Equal(0, status.Widths.Gpu);
        Assert.Contains(
            "up to 3 requests in parallel (online 2, CPU 1, GPU 0)",
            status.StageText,
            StringComparison.Ordinal);

        model.CancelConversionCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void The_screen_offers_the_recovery_controls_and_the_view_model_surface()
    {
        string xaml = File.ReadAllText(Path.Combine(WorkPaths.RepoRoot, "src", "StoneText.App", "MainWindow.xaml"));

        Assert.Contains("ResumeConversionButton", xaml, StringComparison.Ordinal);
        Assert.Contains("DiscardConversionButton", xaml, StringComparison.Ordinal);
        Assert.Contains("ConversionRecoveryNotice", xaml, StringComparison.Ordinal);
        Assert.Contains("{Binding IsRecoveryOffered", xaml, StringComparison.Ordinal);
        Assert.Contains("{Binding ResumeConversionCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("{Binding DiscardConversionCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("StartConvertingButton", xaml, StringComparison.Ordinal);
        Assert.Contains("CancelConversionButton", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ConversionProgressBar", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ConversionStatus", xaml, StringComparison.Ordinal);
        Assert.Contains("ConversionFailure", xaml, StringComparison.Ordinal);
        Assert.Contains("ConversionLockedNotice", xaml, StringComparison.Ordinal);
        Assert.Contains("{Binding IsBookLocked", xaml, StringComparison.Ordinal);
        Assert.Contains("{Binding ConversionLockedText", xaml, StringComparison.Ordinal);

        PropertyInfo[] properties = typeof(MainWindowViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.Contains(properties, property => property.Name == "ResumeConversionCommand");
        Assert.Contains(properties, property => property.Name == "DiscardConversionCommand");
        Assert.Contains(properties, property => property.Name == "IsRecoveryOffered");
        Assert.Contains(properties, property => property.Name == "RecoveryNoticeText");
    }

    [Fact]
    public async Task An_unfinished_conversion_offers_resume_or_discard_and_resume_fills_the_book()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-recovery-offer");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, provider);
        var model = new MainWindowViewModel(workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        Assert.True(model.IsRecoveryOffered);
        Assert.Equal(
            "Unfinished conversion: \"ready.epub\" — 2 of 10 chunks committed. Resume continues only the missing chunks; "
            + "Discard deletes only this conversion's working data.",
            model.RecoveryNoticeText);
        Assert.Equal(
            "An unfinished conversion exists. Resume it or discard its working data before starting another book; "
            + "the book and its cast stay frozen.",
            model.ConversionLockedText);
        Assert.True(model.IsBookLocked);
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.True(model.ResumeConversionCommand.CanExecute(null));
        Assert.True(model.DiscardConversionCommand.CanExecute(null));

        await model.ResumeConversionAsync();

        // The resume finishes the book: the remaining chunks synthesize, both metadata copies
        // commit, the work tree is removed, and the book is complete and unlocked.
        Assert.Equal(ConversionPhase.Completed, workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(10, workflow.ReadSnapshot().Conversion.CompletedChunks);
        Assert.Equal(8, provider.Requests.Count);
        // The finished book's surfaces are cleared with its working data: the chapter rows, the
        // review, and the cast roles are gone, so Casting shows its no-book prompt until the next
        // import.
        Assert.Empty(model.Rows);
        Assert.Empty(model.ReviewRows);
        Assert.Empty(model.Casting.RoleRows);
        Assert.True(model.Casting.ShowRoleListPrompt);
        Assert.Equal("Import a book to cast", model.Casting.RoleListPromptText);
        Assert.False(model.IsRecoveryOffered);
        Assert.False(model.IsBookLocked);
        Assert.Equal("", model.RecoveryNoticeText);
        Assert.Equal("", model.ConversionLockedText);
        Assert.Equal(
            "Book complete: 2 of 2 chapter parts and both metadata copies saved. "
            + "The working data was removed; import an EPUB to start another book.",
            workflow.ReadSnapshot().Conversion.StageText);
        Assert.True(model.ImportCommand.CanExecute(null));
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.False(Directory.Exists(ready.Tree.Root));
    }

    [Fact]
    public async Task A_resume_failure_raises_ConversionFailed_and_stays_offered()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-recovery-failure");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor(ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, provider);
        var model = new MainWindowViewModel(workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        var failures = new List<string>();
        model.ConversionFailed += failures.Add;

        await model.ResumeConversionAsync();

        string message = Assert.Single(failures);
        Assert.Equal(model.ConversionFailureText, message);
        Assert.Contains("Narrator", message, StringComparison.Ordinal);
        Assert.Contains(ReadyBook.NarratorVoice, message, StringComparison.Ordinal);
        Assert.Equal(ConversionPhase.Failed, workflow.ReadSnapshot().Conversion.Phase);
        Assert.True(model.IsRecoveryOffered);
        Assert.True(model.IsBookLocked);
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.Equal(2, model.Rows.Count);
        Assert.Empty(provider.Requests);
        Assert.Equal(
            ReadyBook.NarratorVoice,
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice.VoiceId);
    }

    [Fact]
    public async Task A_finalize_pending_offer_says_so_and_keeps_the_book_locked()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-finalize-pending");
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider _) = ReadyModel(caseDirectory);
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string booksParent = Path.Combine(caseDirectory, "data", "books");
        // The parent copy path is a directory, so every chunk commits and finalization fails.
        Directory.CreateDirectory(BookOutput.ParentMetadataPath(booksParent, folder));

        await model.StartConversionAsync();

        Assert.Equal(ConversionPhase.Failed, workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(
            "Unfinished conversion: \"ready.epub\" — all 10 chunks are committed; finalization is pending. "
            + "Resume writes the missing metadata copy; Discard deletes only this conversion's working data.",
            model.RecoveryNoticeText);
        Assert.True(model.IsRecoveryOffered);
        Assert.True(model.IsBookLocked);
        Assert.True(model.ResumeConversionCommand.CanExecute(null));
        Assert.True(model.DiscardConversionCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancelling_a_resumed_run_keeps_the_offer_and_the_lock()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-vm-recovery-cancel");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, CancellationToken.None);
        });
        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, provider, requestedConcurrency: 1);
        var model = new MainWindowViewModel(workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        Task run = model.ResumeConversionAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(model.IsConverting);
        Assert.True(model.IsBookLocked);
        Assert.False(model.ResumeConversionCommand.CanExecute(null));
        Assert.False(model.DiscardConversionCommand.CanExecute(null));
        Assert.False(model.ImportCommand.CanExecute(null));

        model.CancelConversionCommand.Execute(null);
        release.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ConversionPhase.Cancelled, workflow.ReadSnapshot().Conversion.Phase);
        Assert.True(model.IsRecoveryOffered);
        Assert.True(model.IsBookLocked);
        Assert.False(model.IsConverting);
        Assert.Contains(
            "cancelled",
            workflow.ReadSnapshot().Conversion.StageText,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unfinished", workflow.ReadSnapshot().Conversion.StageText, StringComparison.Ordinal);
        Assert.Equal(2, Directory.GetFiles(NativeDirectory(workflow), "*.mp3").Length);
        Assert.True(model.ResumeConversionCommand.CanExecute(null));
        Assert.True(model.DiscardConversionCommand.CanExecute(null));
    }
}
