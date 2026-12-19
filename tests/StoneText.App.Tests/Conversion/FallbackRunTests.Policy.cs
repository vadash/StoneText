using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The retry decision at the provider-policy seam: the provider's own declaration decides whether
/// a failure is retried, never its online requirement.
/// </summary>
public sealed partial class FallbackRunTests
{
    [Fact]
    public async Task A_provider_that_declares_retryable_failures_gets_one_retry_when_it_needs_no_network()
    {
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> writeMp3 =
            ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2);
        int calls = 0;
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new TtsFailedException(
                        "The service closed the connection.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return writeMp3(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1) with
            {
                OnlineRequired = false,
                Policy = new TtsProviderPolicy(
                    FailureMayBeRetried: true, MayServeAsFallback: false, RequiresFallbackVoices: true),
            });
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("policy-retry"),
            provider,
            requestedConcurrency: 1,
            extraProviders: [phonon]);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        // Ten chunks, one failed first attempt, ten commits: the retry is the extra request.
        Assert.Equal(11, provider.Requests.Count);
        string retried = provider.Requests[0].Text;
        // Both chapters share the heading title, so the retried heading text appears three times.
        Assert.Equal(3, provider.Requests.Count(request => request.Text == retried));
        Assert.Empty(phonon.Requests);
    }

    [Fact]
    public async Task A_provider_that_declares_nothing_gets_no_retry_even_when_it_needs_the_network()
    {
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) => throw new TtsFailedException(
                "The service is unreachable.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.ProviderUnavailable),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1) with { Policy = TtsProviderPolicy.None });
        ScriptedProvider phonon = FallbackProvider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("policy-no-retry"),
            provider,
            requestedConcurrency: 1,
            extraProviders: [phonon]);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Single(provider.Requests);
        Assert.Empty(phonon.Requests);
    }
}
