using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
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
        var model = new MainWindowViewModel(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline);

        Task run = model.StartConversionAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(model.IsConverting);
        Assert.True(model.IsBookLocked);
        Assert.False(string.IsNullOrEmpty(model.ConversionLockedText));
        Assert.False(model.StartConversionCommand.CanExecute(null));

        model.CancelConversionCommand.Execute(null);
        gate.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(20));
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
            unfinished: new ConversionRecoveryOffer("0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f", "ready.epub", "ready", 2, 8));

        Assert.False(unlocked.IsBookLocked);
        Assert.True(inFlight.IsBookLocked);
        Assert.True(checkpointed.IsBookLocked);
        Assert.True(unfinished.IsBookLocked);

        Assert.Equal("", MainWindowViewModel.LockNoticeFor(unlocked));
        string[] lockedNotices =
        [
            MainWindowViewModel.LockNoticeFor(inFlight),
            MainWindowViewModel.LockNoticeFor(checkpointed),
            MainWindowViewModel.LockNoticeFor(unfinished),
        ];
        Assert.All(lockedNotices, notice => Assert.False(string.IsNullOrEmpty(notice)));
        Assert.Equal(3, lockedNotices.Distinct(StringComparer.Ordinal).Count());
    }

    private static BookSnapshot Snapshot(
        bool conversionCheckpointed,
        bool conversionInFlight,
        ConversionRecoveryOffer? unfinished) =>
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
                "",
                0,
                0,
                0,
                0,
                1,
                1,
                false,
                Failure: null,
                0,
                []),
            ConversionCheckpointed: conversionCheckpointed,
            ConversionInFlight: conversionInFlight,
            Unfinished: unfinished,
            AnalysisAttempted: false,
            AnalysisInFlight: false);
}
