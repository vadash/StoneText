using StoneText.App.Conversion;
using StoneText.App.OmniVoice;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// A resident worker can answer a chunk with a well-formed WAV that holds no samples. That is the
/// provider producing no audio, not a failed write, so the run retries the chunk instead of
/// ending an overnight conversion on one transient empty generation.
/// </summary>
public sealed partial class FallbackRunTests
{
    [Fact]
    public async Task An_empty_wav_is_retried_and_the_conversion_continues()
    {
        int calls = 0;
        var omniVoice = new ScriptedProvider(
            ConversionTestSupport.CatalogForProvider(
                OmniVoiceProvider.ProviderId,
                ReadyBook.NarratorVoice,
                ReadyBook.UnknownVoice,
                ReadyBook.TomVoice),
            (request, settings, cancellation) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                if (Interlocked.Increment(ref calls) == 1)
                {
                    File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.WavFrames(0));
                    return OmniVoiceProvider.Complete(request, request.DestinationPath);
                }
                File.WriteAllBytes(request.DestinationPath, ConversionTestSupport.WavFrames(2));
                return ScriptedProvider.WavResult(request, 2);
            },
            ScriptedProviderDescriptions.Wav with
            {
                ProviderId = OmniVoiceProvider.ProviderId,
                Device = OmniVoiceProvider.Device,
                Policy = new TtsProviderPolicy(
                    FailureMayBeRetried: true, MayServeAsFallback: true, RequiresFallbackVoices: false),
            });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("fallback-empty-wav"),
            omniVoice,
            requestedConcurrency: 1,
            voiceProvider: OmniVoiceProvider.ProviderId);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.Equal(11, omniVoice.Requests.Count);
        // Both chapters share the heading title, so the retried heading text appears three times.
        Assert.Equal(3, omniVoice.Requests.Count(request => request.Text == omniVoice.Requests[0].Text));
    }
}
