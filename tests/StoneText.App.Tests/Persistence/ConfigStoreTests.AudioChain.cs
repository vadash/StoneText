using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The audio-chain toggle contract: omitted keys read as all-on and invalid values fail by field.
/// The full-record round trip owns present values.
/// </summary>
public sealed partial class ConfigStoreTests
{
    [Fact]
    public void Config_without_chain_keys_loads_all_six_effects_on()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.True(config.EqualizerEnabled);
        Assert.True(config.DeEsserEnabled);
        Assert.True(config.CompressorEnabled);
        Assert.True(config.SilenceRemovalEnabled);
        Assert.True(config.NormalizeEnabled);
        Assert.True(config.FadeInEnabled);
    }

    [Fact]
    public void Invalid_chain_value_is_rejected_by_field()
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: """{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "equalizer_enabled": "yes" }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("export.equalizer_enabled", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

}
