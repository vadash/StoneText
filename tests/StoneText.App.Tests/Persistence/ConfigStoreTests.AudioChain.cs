using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The audio-chain toggle contract: configs written before the chain existed omit the six keys
/// and read as all-on, present keys load verbatim, and invalid values are rejected by field.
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
    public void Present_chain_keys_load_verbatim()
    {
        string directory = WriteConfig(
            DefaultPhonon,
            export: """{ "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "equalizer_enabled": false, "deesser_enabled": false, "compressor_enabled": false, "silence_removal_enabled": false, "normalize_enabled": false, "fade_in_enabled": false }""");

        AppConfig config = ConfigStore.Load(directory);

        Assert.False(config.EqualizerEnabled);
        Assert.False(config.DeEsserEnabled);
        Assert.False(config.CompressorEnabled);
        Assert.False(config.SilenceRemovalEnabled);
        Assert.False(config.NormalizeEnabled);
        Assert.False(config.FadeInEnabled);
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

    [Fact]
    public void Save_round_trips_chain_toggles()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-chain");
        AppConfig config = ValidConfig(directory) with
        {
            EqualizerEnabled = false,
            FadeInEnabled = false,
        };

        ConfigStore.Save(config, directory);
        AppConfig loaded = ConfigStore.Load(directory);

        Assert.False(loaded.EqualizerEnabled);
        Assert.True(loaded.DeEsserEnabled);
        Assert.True(loaded.CompressorEnabled);
        Assert.True(loaded.SilenceRemovalEnabled);
        Assert.True(loaded.NormalizeEnabled);
        Assert.False(loaded.FadeInEnabled);
    }

    [Fact]
    public void Import_applies_present_chain_keys_and_keeps_missing_ones()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import-chain");
        AppConfig current = ValidConfig(directory) with { CompressorEnabled = false };
        const string json = """{ "export": { "equalizer_enabled": false } }""";

        ConfigImport imported = ConfigStore.Import(json, current);

        Assert.Equal(1, imported.Applied);
        Assert.Equal(18, imported.Kept);
        Assert.Equal(0, imported.Ignored);
        Assert.False(imported.Config.EqualizerEnabled);
        Assert.False(imported.Config.CompressorEnabled);
        Assert.True(imported.Config.NormalizeEnabled);
    }
}
