using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Fixtures;

/// <summary>
/// Forwards every report to each inner progress in order, so one run can feed a collector and a
/// work-tree capture at the same time.
/// </summary>
internal sealed class TeeProgress(params IProgress<ConversionProgress>[] targets) : IProgress<ConversionProgress>
{
    public void Report(ConversionProgress value)
    {
        foreach (IProgress<ConversionProgress> target in targets)
            target.Report(value);
    }
}

/// <summary>
/// An <see cref="IProgress{T}"/> that runs its callback synchronously on the reporting thread.
/// Workflow progress reporting is synchronous, so a test can observe the durable work tree at the
/// exact moment a stage is reported — for example copying the tree aside at <c>"finalized"</c>
/// before the cleanup removes it.
/// </summary>
internal sealed class InlineProgress(Action<ConversionProgress> onReport) : IProgress<ConversionProgress>
{
    public void Report(ConversionProgress value) => onReport(value);
}

/// <summary>Raises an awaitable signal for the first progress report that satisfies a predicate,
/// which keeps the tests free of polling and sleeps. The reports themselves are a UI feed and are
/// asserted only by the smoke run.</summary>
internal sealed class CollectingProgress(Func<ConversionProgress, bool> signal) : IProgress<ConversionProgress>
{
    private readonly TaskCompletionSource<ConversionProgress> _signalled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<ConversionProgress> Signalled => _signalled.Task;

    public void Report(ConversionProgress value)
    {
        if (signal.Invoke(value))
            _signalled.TrySetResult(value);
    }
}
