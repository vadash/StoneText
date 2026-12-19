using StoneText.App.Conversion;
using StoneText.App.OmniVoice;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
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
            OmniVoiceFixtureLogEntry[] attemptRequests =
                [.. requests.Where(entry => entry.Text == "Hello there.")];
            Assert.Equal(2, attemptRequests.Length);
            Assert.Equal(attemptRequests[0].Voice, attemptRequests[1].Voice);
            Assert.All(attemptRequests, entry => Assert.Equal("en", entry.Language));
            Assert.All(
                attemptRequests,
                entry => Assert.Equal(
                    Path.Combine(ready.Tree.Root, "anchors", $"{entry.Voice}.pt"),
                    entry.AnchorPath));
            Assert.NotNull(attemptRequests[0].Seed);
            Assert.NotEqual(attemptRequests[0].Seed, attemptRequests[1].Seed);
            Assert.Equal(
                [false, true],
                attemptRequests.Select(entry => entry.AnchorExisted ?? false).ToArray());
            Assert.True(
                File.Exists(capture.PathOf("anchors", $"{attemptRequests[0].Voice}.pt")),
                "The designed-voice anchor was not persisted in the work tree.");

            // Every committed chunk is the WAV the worker wrote, with no fallback audio.
            ConversionWorkTree captured = ConversionWorkTree.Open(capture.CopyRoot);
            string[] audio = [.. Directory.GetFiles(captured.Native)
                .Where(path => Path.GetExtension(path) != ".json")];
            Assert.Equal(status.TotalChunks, audio.Length);
            Assert.All(audio, path => Assert.Equal(".wav", Path.GetExtension(path)));
        }
    }

    [Fact]
    public async Task Designed_voice_anchor_persists_across_a_conversion_resume()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-anchor-resume");
        var firstProvider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 1 });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("omnivoice-anchor-resume-ready"),
            firstProvider,
            requestedConcurrency: 1,
            voiceProvider: OmniVoiceProvider.ProviderId,
            voiceIds: RoleVoice,
            extraProviders: [ScriptedProviderDescriptions.OfflineCastingProvider()]);
        using (firstProvider)
        {
            using var cancellation = new CancellationTokenSource();
            var progress = new InlineProgress(report =>
            {
                if (report.Stage == "synthesizing" && report.CompletedChunks >= 2)
                    cancellation.Cancel();
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => ready.Workflow.StartConversionAsync(cancellation.Token, progress).WaitAsync(Wait));
        }

        string anchorPath = Path.Combine(ready.Tree.Root, "anchors", "stone-elowen.pt");
        Assert.True(File.Exists(anchorPath), "The first run never created the designed-voice anchor.");
        string anchorHash = ConversionTestSupport.Sha256OfFile(anchorPath);
        int elowenRequestsBeforeResume = fixture.LogEntries().Count(
            entry => entry.Event == "request" && entry.Voice == OmniVoiceFixture.Elowen);

        using var resumedProvider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 1 });
        BookWorkflow reopened = ReadyWorkflow.Open(
            ready.DataRoot,
            resumedProvider,
            requestedConcurrency: 1,
            extraProviders: [ScriptedProviderDescriptions.OfflineCastingProvider()]);
        string? resumedAnchorHash = null;
        var resumeProgress = new InlineProgress(report =>
        {
            if (report.Stage == "finalized" && File.Exists(anchorPath))
                resumedAnchorHash = ConversionTestSupport.Sha256OfFile(anchorPath);
        });
        await reopened.ResumeConversionAsync(CancellationToken.None, resumeProgress).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.Equal(anchorHash, resumedAnchorHash);
        OmniVoiceFixtureLogEntry[] resumedNarrator = [.. fixture.LogEntries()
            .Where(entry => entry.Event == "request" && entry.Voice == OmniVoiceFixture.Elowen)
            .Skip(elowenRequestsBeforeResume)];
        Assert.NotEmpty(resumedNarrator);
        Assert.All(resumedNarrator, entry => Assert.True(entry.AnchorExisted));
        Assert.All(resumedNarrator, entry => Assert.Equal(anchorPath, entry.AnchorPath));
    }
}
