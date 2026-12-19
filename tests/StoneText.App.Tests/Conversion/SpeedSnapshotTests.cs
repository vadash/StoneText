using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Per-role speed frozen into the checkpoint: the assignment carries the factor additively, a
/// checkpoint written before the field existed reads it as null, and the synthesis settings
/// resolve one factor from either spelling.
/// </summary>
public sealed class SpeedSnapshotTests
{
    [Fact]
    public void An_assignment_speed_round_trips_through_the_checkpoint_json()
    {
        var assignment = new SnapshotAssignment(
            Role: "1",
            CharacterId: "1",
            Provider: "edge",
            VoiceId: "en-US-AriaNeural",
            Provenance: "manual",
            Speed: 1.1);

        byte[] bytes = ConversionJson.SerializeToUtf8(assignment);
        SnapshotAssignment restored = JsonSerializer.Deserialize<SnapshotAssignment>(bytes, ConversionJson.Options)!;

        Assert.Equal(1.1, restored.Speed);
    }

    [Fact]
    public void A_checkpoint_without_speed_reads_it_as_null()
    {
        const string legacyJson = """
            {"role":"1","character_id":"1","provider":"edge","voice_id":"en-US-AriaNeural","provenance":"manual","fallback_provider":null,"fallback_voice_id":null}
            """;

        SnapshotAssignment restored = JsonSerializer.Deserialize<SnapshotAssignment>(legacyJson, ConversionJson.Options)!;

        Assert.Null(restored.Speed);
    }

    [Theory]
    [InlineData(1.1, null, 1.1)]
    [InlineData(null, "+10%", 1.1)]
    [InlineData(null, "-15%", 0.85)]
    [InlineData(null, null, null)]
    public void Settings_resolve_one_speed_factor_from_either_spelling(
        double? speed, string? rate, double? expected)
    {
        var settings = new TtsSynthesisSettings { Speed = speed, Rate = rate };

        Assert.True(settings.TryEffectiveSpeed(out double? factor));
        Assert.Equal(expected, factor);
    }

    [Fact]
    public void An_out_of_range_rate_does_not_resolve()
    {
        var settings = new TtsSynthesisSettings { Rate = "+40%" };

        Assert.False(settings.TryEffectiveSpeed(out _));
    }
}
