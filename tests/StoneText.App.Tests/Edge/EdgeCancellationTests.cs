using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Genuine asyncio cancellation through the real protocol path: a fixture worker runs a real
/// long-running task, the client's cancel op interrupts it via the worker's thread-safe task
/// cancellation, the coroutine observes the cancellation, and no output — committed or partial
/// — survives. Live-service cancellation belongs to the smoke slice; this proves the wiring.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class EdgeCancellationTests
{
    [Fact]
    public void Cancel_op_interrupts_the_running_task_and_commits_nothing()
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options("cancel-real");
        using var provider = new EdgeProvider(options);
        string destination = Path.Combine(options.WorkingDirectory, "chunk.mp3");
        var request = new TtsSynthesisRequest(new VoiceReference("edge", "en-US-AriaNeural"), "Hello.", destination);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        OperationCanceledException cancelled = Assert.Throws<OperationCanceledException>(
            () => provider.Synthesize(request, TtsSynthesisSettings.Default, cancellation.Token));

        // Cancellation is its own outcome, distinct from the five failure categories.
        Assert.IsNotType<TtsFailedException>(cancelled);
        // The coroutine observed the cancellation through the real asyncio path (carried in
        // the stderr tail of the cancel outcome message).
        Assert.Contains("fixture observed CancelledError", cancelled.Message, StringComparison.Ordinal);
        // Nothing survives: no committed output, no partial temporary file.
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(destination + ".part"));
    }
}
