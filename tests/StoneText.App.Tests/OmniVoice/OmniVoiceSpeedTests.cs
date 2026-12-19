using System.Text.Json;
using StoneText.App.OmniVoice;
using StoneText.App.Speech;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// Per-role speed at the OmniVoice seam: the protocol carries the factor only when set, the
/// description declares both control words, and an out-of-range factor is a typed invalid
/// request.
/// </summary>
[Trait("Tier", "Integration")]
public sealed class OmniVoiceSpeedTests
{
    [Fact]
    public void Protocol_requests_carry_speed_only_when_set()
    {
        using JsonDocument designedAbsent = JsonDocument.Parse(
            OmniVoiceProtocol.SynthesizeRequest("id", "stone-elowen", "Hello.", "instruct", "dest.wav"));
        Assert.False(designedAbsent.RootElement.TryGetProperty("speed", out _));

        using JsonDocument designedPresent = JsonDocument.Parse(
            OmniVoiceProtocol.SynthesizeRequest(
                "id", "stone-elowen", "Hello.", "instruct", "dest.wav", speed: 1.1));
        Assert.Equal(1.1, designedPresent.RootElement.GetProperty("speed").GetDouble());

        using JsonDocument customPresent = JsonDocument.Parse(
            OmniVoiceProtocol.CustomSynthesizeRequest(
                "id", "my-voice", "Hello.", "ref.wav", "Ref.", "dest.wav", speed: 0.9));
        Assert.Equal(0.9, customPresent.RootElement.GetProperty("speed").GetDouble());
    }

    [Fact]
    public void Describe_declares_rate_and_speed_controls()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-speed-controls");
        using var provider = new OmniVoiceProvider(fixture.Options());

        Assert.Contains("rate", provider.Describe().SupportedControls);
        Assert.Contains("speed", provider.Describe().SupportedControls);
    }

    [Fact]
    public void An_out_of_range_speed_is_rejected_as_an_invalid_request()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-speed-range");
        using var provider = new OmniVoiceProvider(fixture.Options());
        var request = new TtsSynthesisRequest(
            new VoiceReference(OmniVoiceProvider.ProviderId, OmniVoiceFixture.Elowen),
            "Hello.",
            fixture.Destination("speed-range"));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => provider.Synthesize(request, new TtsSynthesisSettings { Speed = 0.80 }, CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }
}
