using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The dock's conversion facts: the header's live chunk and part counts, one row per exported
/// chapter part with no per-chunk rows, and the cleared header and track once the run settles.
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
