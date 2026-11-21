using StoneText.App.Activity;
using StoneText.App.BookProcessing;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The dock's conversion facts: the header's live chunk and part counts, one row per exported
/// chapter part with no per-chunk rows, the cleared header and track once the run settles, and
/// the completion receipt that names the resolved output folder.
/// </summary>
public sealed partial class ActivityDockTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The expected live conversion state did not appear.");
            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task A_conversion_notes_one_row_per_exported_chapter_part_and_no_per_chunk_rows()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-conversion-parts");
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

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(2, status.CompletedParts);
        IReadOnlyList<string> messages = Messages(model.Activity);
        int partRows = messages.Count(message =>
            message.StartsWith("Chapter ", StringComparison.Ordinal)
            && message.Contains("exported", StringComparison.Ordinal));
        Assert.Equal(status.CompletedParts, partRows);
        Assert.Single(
            messages,
            message => message.StartsWith("Conversion started", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, message => message.Contains("chunk-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_running_conversion_names_its_committed_chunk_and_part_counts_in_the_header()
    {
        GatedConversion gated = GatedConversionModel(WorkPaths.NewCaseDirectory("activity-conversion-header"));
        Task run = gated.Model.StartConversionAsync();
        try
        {
            await gated.Entered.Task.WaitAsync(Wait);
            await WaitUntilAsync(() => gated.Model.Activity.StateText.Contains(
                "1 of 2 chapter parts", StringComparison.Ordinal));

            ConversionStatus live = gated.Ready.Workflow.ReadSnapshot().Conversion;
            Assert.Equal(8, live.TotalChunks);
            Assert.Equal(2, live.TotalParts);
            Assert.True(live.CompletedParts >= 1);
            Assert.Contains("of 8 chunks", gated.Model.Activity.StateText, StringComparison.Ordinal);
            Assert.Contains("1 of 2 chapter parts", gated.Model.Activity.StateText, StringComparison.Ordinal);
            Assert.True(gated.Model.Activity.HasProgress);
            Assert.InRange(gated.Model.Activity.ProgressPercent!.Value, 1, 99);
        }
        finally
        {
            await CancelAndSettleAsync(gated, run);
        }
    }

    [Fact]
    public async Task The_header_and_progress_clear_when_the_conversion_settles()
    {
        GatedConversion gated = GatedConversionModel(WorkPaths.NewCaseDirectory("activity-conversion-settled"));
        Task run = gated.Model.StartConversionAsync();
        try
        {
            await gated.Entered.Task.WaitAsync(Wait);
            await WaitUntilAsync(() => gated.Model.Activity.HasProgress);
        }
        finally
        {
            await CancelAndSettleAsync(gated, run);
        }

        Assert.Equal(ConversionPhase.Cancelled, gated.Ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal("", gated.Model.Activity.StateText);
        Assert.False(gated.Model.Activity.HasProgress);
        Assert.Null(gated.Model.Activity.ProgressPercent);
    }

    [Fact]
    public async Task A_completed_conversion_shows_the_resolved_output_folder_as_the_receipt()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-conversion-receipt");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        ImportResult import = ready.Workflow.ReadSnapshot().Import!;
        // Resolved from the captured import, never from the receipt itself, so a view that
        // composed the folder name from parts would disagree with this value.
        string resolved = BookOutput.DirectoryFor(
            BookOutput.BooksParent(ready.Workflow.DataRoot), import.BookStem, import.ConversionId);
        MainWindowViewModel model = ConversionModel(ready, provider);

        await model.StartConversionAsync();

        Assert.True(model.Activity.HasReceipt);
        Assert.Equal(resolved, model.Activity.ReceiptFolderPath);
        Assert.True(Directory.Exists(resolved), $"The resolved output folder {resolved} is missing.");
    }

    [Fact]
    public async Task A_cleanup_pending_notes_one_warning_row_and_keeps_the_detailed_page_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("activity-cleanup-pending");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        string workRoot = ready.Tree.Root;
        using WorkTreeCapture retained = await FinalizedConversion.RetainAsync(ready);
        string lockedPath = ConversionWorkTree.Open(workRoot).NativeAudio("chunk-000000", "mp3");
        BookWorkflow workflow = ReadyWorkflow.Open(ready.DataRoot, provider);
        var model = new MainWindowViewModel(
            workflow,
            new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot));
        model.Activity.IsExpanded = false;

        using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            await model.ResumeConversionAsync();

        Assert.Equal(ConversionPhase.CleanupPending, workflow.ReadSnapshot().Conversion.Phase);
        Assert.False(string.IsNullOrEmpty(model.ConversionFailureText));
        IReadOnlyList<ActivityRowViewModel> rows = [.. model.Activity.Groups.SelectMany(group => group.Rows)];
        ActivityRowViewModel warning = Assert.Single(rows, row => row.Kind == ActivityKind.Warning);
        Assert.Contains("working data could not be removed", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(lockedPath, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, row => row.Kind == ActivityKind.Error);
        Assert.False(model.Activity.IsExpanded);
    }

    [Fact]
    public void The_receipt_commands_hand_the_view_model_the_resolved_folder()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("activity-receipt-commands");
        string folder = BookOutput.DirectoryFor(
            BookOutput.BooksParent(dataRoot), "ready", ReadyWorkflow.ConversionId);
        string? opened = null;
        string? copied = null;
        var dock = new ActivityDockViewModel(
            MarshalInline,
            dataRoot,
            () => FixedAt,
            path => { opened = path; return true; },
            text => copied = text);

        dock.ShowReceipt(folder);
        dock.OpenReceiptFolderCommand.Execute(null);
        dock.CopyReceiptPathCommand.Execute(null);

        Assert.Equal(folder, opened);
        Assert.Equal(folder, copied);
    }

    [Fact]
    public void The_receipt_stays_until_the_next_conversion_run()
    {
        string folder = BookOutput.DirectoryFor(
            BookOutput.BooksParent(WorkPaths.NewCaseDirectory("activity-receipt-retention")),
            "ready",
            ReadyWorkflow.ConversionId);
        ActivityDockViewModel dock = Dock();

        dock.ShowReceipt(folder);
        // A repeated settled sync keeps the same receipt and writes nothing new.
        dock.ShowReceipt(folder);
        Assert.True(dock.HasReceipt);
        Assert.Equal(folder, dock.ReceiptFolderPath);

        dock.BeginRun(ActivityScope.Book, "Import");
        dock.Note(ActivityKind.Note, ActivityScope.Book, "Imported ready.epub.");
        Assert.True(dock.HasReceipt);
        Assert.Equal(folder, dock.ReceiptFolderPath);

        dock.BeginRun(ActivityScope.Conversion, "Conversion");
        Assert.False(dock.HasReceipt);
        Assert.Equal("", dock.ReceiptFolderPath);
    }

    [Fact]
    public void A_failed_opener_notes_one_error_row_and_never_throws()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("activity-receipt-open-failure");
        string folder = BookOutput.DirectoryFor(
            BookOutput.BooksParent(dataRoot), "ready", ReadyWorkflow.ConversionId);
        Func<string, bool>[] openers =
        [
            _ => false,
            _ => throw new IOException("The shell is gone."),
        ];

        foreach (Func<string, bool> opener in openers)
        {
            var dock = new ActivityDockViewModel(MarshalInline, dataRoot, () => FixedAt, opener);
            dock.ShowReceipt(folder);

            dock.OpenReceiptFolderCommand.Execute(null);

            Assert.Equal(1, ErrorCount(dock));
            Assert.True(dock.HasReceipt);
        }
    }

    private static MainWindowViewModel ConversionModel(ReadyWorkflow ready, ScriptedProvider provider) =>
        new(
            ready.Workflow,
            new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot));

    /// <summary>
    /// A ready book whose second part encode blocks until released, so the first exported part
    /// reaches the dock while the run is still in flight.
    /// </summary>
    private static GatedConversion GatedConversionModel(string caseDirectory)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int encodes = 0;
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) =>
            {
                if (Interlocked.Increment(ref encodes) == 2)
                {
                    entered.TrySetResult();
                    release.Task.Wait(CancellationToken.None);
                    cancellation.ThrowIfCancellationRequested();
                }
                double duration = request.SourceAudioPaths.Sum(ConversionTestSupport.MeasuredDurationOf)
                    + ScriptedOpusEncoder.GapSecondsOf(request);
                return ScriptedOpusEncoder.WritePart(request, duration);
            },
        };
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, encoder: encoder);
        var model = new MainWindowViewModel(
            ready.Workflow,
            new TtsProviderRegistry(provider),
            MarshalInline,
            TestSettings.For(ready.Workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(ready.Workflow.DataRoot));
        return new GatedConversion(ready, model, entered, release);
    }

    private static async Task CancelAndSettleAsync(GatedConversion gated, Task run)
    {
        gated.Model.CancelConversionCommand.Execute(null);
        gated.Release.TrySetResult();
        await run.WaitAsync(Wait);
    }

    private sealed record GatedConversion(
        ReadyWorkflow Ready,
        MainWindowViewModel Model,
        TaskCompletionSource Entered,
        TaskCompletionSource Release);
}
