using StoneText.App.Conversion;
using StoneText.App.OmniVoice;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The retry rule over the real fixture worker: a synthesis failure the provider declares
/// retryable is retried once on the same chunk, the retry reuses the resident process, and the
/// chunk commits in the provider's native WAV without a fallback substitution.
/// </summary>
public sealed partial class OmniVoiceWorkflowTests
{
    [Fact]
    public async Task A_worker_synthesis_failure_is_retried_exactly_once_and_the_chunk_commits()
    {
        (OmniVoiceFixture fixture, OmniVoiceProvider provider, ReadyWorkflow ready) =
            CreateReadyConversion("omnivoice-retry", failMarker: "Hello there.");
        using (provider)
        using (var capture = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(ready.DataRoot, "completed-work")))
        {
            await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.AtFinalized).WaitAsync(Wait);

            ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
            Assert.Equal(ConversionPhase.Completed, status.Phase);
            Assert.Equal(status.TotalChunks, status.CompletedChunks);
            Assert.Equal(0, status.FallbackChunks);
            Assert.True(capture.Captured, "The run never reported finalized, so its work tree was not captured.");

            // The fixture fails the first attempt of the dialogue chunk and succeeds on the retry,
            // so exactly one text has two requests and every other text has one.
            OmniVoiceFixtureLogEntry[] requests = [.. fixture.LogEntries()
                .Where(entry => entry.Event == "request")];
            Assert.Equal(status.TotalChunks + 1, requests.Length);
            Assert.Equal(
                ["Hello there.", "Hello there."],
                requests.Where(entry => entry.Text == "Hello there.").Select(entry => entry.Text!).ToArray());
            Assert.Equal(
                ["request", "failed", "request", "done"],
                fixture.LogEntries().Where(entry => entry.Text == "Hello there.")
                    .Select(entry => entry.Event).ToArray());
            Assert.Single(fixture.LogEntries().Select(entry => entry.Pid).Distinct());

            // Every committed chunk is the WAV the worker wrote, with no fallback audio.
            ConversionWorkTree captured = ConversionWorkTree.Open(capture.CopyRoot);
            string[] audio = [.. Directory.GetFiles(captured.Native)
                .Where(path => Path.GetExtension(path) != ".json")];
            Assert.Equal(status.TotalChunks, audio.Length);
            Assert.All(audio, path => Assert.Equal(".wav", Path.GetExtension(path)));
        }
    }
}
