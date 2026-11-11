using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.VoiceFix;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// One frozen-book fact drives the lock notice and the start gate, so no lock term can leave the
/// notice visible with empty text, or the gate open under a visible notice.
/// </summary>
public sealed class ConversionLockNoticeTests
{
    private static void MarshalInline(Action action) => action();

    [Fact]
    public async Task The_lock_notice_appears_while_a_conversion_runs()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lock-notice");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                entered.TrySetResult();
                gate.Task.Wait(CancellationToken.None);
                cancellation.ThrowIfCancellationRequested();
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, requestedConcurrency: 1);
        var model = new MainWindowViewModel(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));

        Task run = model.StartConversionAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(model.IsConverting);
        Assert.False(model.CanEditInclusion);
        Assert.Equal(
            "A conversion is running; the book and its cast are frozen.",
            model.ConversionLockedText);

        model.CancelConversionCommand.Execute(null);
        gate.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Chapter_inclusion_cannot_move_a_frozen_book_from_its_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lock-row");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        ChapterInclusion target = ready.Workflow.ReadSnapshot().Chapters[1];
        var row = new ChapterRowViewModel(target, ready.Workflow);

        row.Included = false;

        // The write published the unchanged snapshot, so the row shows the value the book still
        // holds.
        Assert.True(row.Included);
    }

    [Fact]
    public async Task A_row_that_outlived_its_book_shows_the_cleared_state()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("row-outlived-book");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        ChapterInclusion target = ready.Workflow.ReadSnapshot().Chapters[1];
        var row = new ChapterRowViewModel(target, ready.Workflow);

        ready.Workflow.DiscardUnfinishedConversion();
        Assert.Null(ready.Workflow.ReadSnapshot().Import);

        // The book cleared before the screen rebuilt its rows, and the row reads inclusion from
        // the live snapshot, so it shows the cleared state instead of a chapter the book dropped.
        Assert.False(row.Included);

        // A cleared book takes no inclusion: the write publishes the unchanged truth, so the row
        // still reads excluded and the book stays without an import.
        row.Included = true;
        Assert.False(row.Included);
        Assert.Null(ready.Workflow.ReadSnapshot().Import);
    }

    [Fact]
    public void The_lock_notice_is_present_exactly_when_the_book_is_locked()
    {
        BookSnapshot unlocked = Snapshot(conversionCheckpointed: false, conversionInFlight: false, unfinished: null);
        BookSnapshot inFlight = Snapshot(conversionCheckpointed: true, conversionInFlight: true, unfinished: null);
        BookSnapshot checkpointed = Snapshot(conversionCheckpointed: true, conversionInFlight: false, unfinished: null);
        BookSnapshot unfinished = Snapshot(
            conversionCheckpointed: true,
            conversionInFlight: false,
            unfinished: new UnfinishedConversion(
                ConversionWorkTree.Open(Path.Combine(Path.GetTempPath(), "stone-text-lock-notice")),
                "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f",
                "ready",
                "ready.epub",
                2,
                8,
                ConversionFinalizeState.None,
                null,
                Pair: null,
                DateTime.UnixEpoch));

        Assert.Null(unlocked.Lock);
        Assert.Equal(BookLock.InFlight, inFlight.Lock);
        Assert.Equal(BookLock.Checkpointed, checkpointed.Lock);
        Assert.Equal(BookLock.Unfinished, unfinished.Lock);

        Assert.False(unlocked.IsBookLocked);
        Assert.True(inFlight.IsBookLocked);
        Assert.True(checkpointed.IsBookLocked);
        Assert.True(unfinished.IsBookLocked);

        BookSnapshot[] states = [unlocked, inFlight, checkpointed, unfinished];
        foreach (BookSnapshot book in states)
            Assert.Equal(book.IsBookLocked, MainWindowViewModel.LockNoticeFor(book.Lock).Length > 0);
    }

    [Fact]
    public void Every_lock_kind_names_itself_in_the_notice()
    {
        string[] expected =
        [
            "A conversion checkpoint was written; the book and its cast are frozen.",
            "A conversion is running; the book and its cast are frozen.",
            "An unfinished conversion exists. Resume it or discard its working data before starting another book; "
            + "the book and its cast stay frozen.",
        ];

        Assert.Equal(expected, Enum.GetValues<BookLock>().Select(bookLock => MainWindowViewModel.LockNoticeFor(bookLock)));
    }

    private static BookSnapshot Snapshot(
        bool conversionCheckpointed,
        bool conversionInFlight,
        UnfinishedConversion? unfinished) =>
        new(
            Import: null,
            Analysis: null,
            Catalog: null,
            Cast: new CastSnapshot(
                [],
                [],
                new CastReadiness(Complete: true, Problems: []),
                0,
                null,
                new AccentSelection(Us: true, Uk: true, Other: false)),
            Conversion: new ConversionStatus(
                ConversionPhase.Idle,
                Stage: null,
                0,
                0,
                0,
                0,
                SynthesisGroupWidths.None,
                Failure: null,
                0,
                []),
            ConversionCheckpointed: conversionCheckpointed,
            ConversionInFlight: conversionInFlight,
            Unfinished: unfinished,
            AnalysisAttempted: false,
            AnalysisInFlight: false,
            CarryOver: null,
            CarriedCast: null,
            VoiceFix: VoiceFixStage.NotRun(settled: true));
}
