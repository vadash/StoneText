using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>The online-analysis knob contract: missing llm loads defaults, present values load verbatim.</summary>
public sealed partial class ConfigStoreTests
{
    [Fact]
    public void Config_without_llm_section_loads_llm_defaults()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(4, config.LlmConcurrency);
        Assert.False(config.OnlineQaEnabled);
        Assert.False(config.OnlineStreamingEnabled);
    }

    [Fact]
    public void Present_llm_values_load_verbatim()
    {
        string directory = WriteConfig(
            DefaultPhonon,
            llm: """{ "concurrency": 7, "qa_enabled": false, "streaming_enabled": true }""");

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(7, config.LlmConcurrency);
        Assert.False(config.OnlineQaEnabled);
        Assert.True(config.OnlineStreamingEnabled);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void Out_of_range_llm_concurrency_is_rejected_by_field(int concurrency)
    {
        string directory = WriteConfig(
            DefaultPhonon,
            llm: $$"""{ "concurrency": {{concurrency}}, "qa_enabled": true, "streaming_enabled": false }""");

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains("llm.concurrency", error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "concurrency": 4, "qa_enabled": "yes", "streaming_enabled": false }""", "llm.qa_enabled")]
    [InlineData("""{ "concurrency": 4, "qa_enabled": true, "streaming_enabled": 1 }""", "llm.streaming_enabled")]
    public void Non_bool_llm_flag_is_rejected_by_field(string llm, string field)
    {
        string directory = WriteConfig(DefaultPhonon, llm: llm);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_round_trips_llm_knobs()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-llm");
        AppConfig config = ValidConfig(directory) with
        {
            LlmConcurrency = 7,
            OnlineQaEnabled = false,
            OnlineStreamingEnabled = true,
        };

        ConfigStore.Save(config, directory);
        AppConfig loaded = ConfigStore.Load(directory);

        Assert.Equal(7, loaded.LlmConcurrency);
        Assert.False(loaded.OnlineQaEnabled);
        Assert.True(loaded.OnlineStreamingEnabled);
        string text = File.ReadAllText(Path.Combine(directory, "config.json"));
        Assert.Contains("\"llm\"", text, StringComparison.Ordinal);
        Assert.Contains("\"concurrency\": 7", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_applies_present_llm_fields_and_keeps_missing_ones()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import-llm");
        AppConfig current = ValidConfig(directory) with
        {
            LlmConcurrency = 7,
            OnlineQaEnabled = false,
            OnlineStreamingEnabled = false,
        };
        const string json = """{ "llm": { "streaming_enabled": true } }""";

        ConfigImport imported = ConfigStore.Import(json, current);

        Assert.Equal(1, imported.Applied);
        Assert.Equal(27, imported.Kept);
        Assert.Equal(0, imported.Ignored);
        Assert.Equal(7, imported.Config.LlmConcurrency);
        Assert.False(imported.Config.OnlineQaEnabled);
        Assert.True(imported.Config.OnlineStreamingEnabled);
    }
}
