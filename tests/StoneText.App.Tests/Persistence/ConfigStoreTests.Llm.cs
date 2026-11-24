using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>The online-analysis knob contract: missing llm loads defaults and wrong types fail by field; the full-record round trip owns present values.</summary>
public sealed partial class ConfigStoreTests
{
    [Fact]
    public void Config_without_llm_section_loads_llm_defaults()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(4, config.LlmConcurrency);
        Assert.False(config.OnlineStreamingEnabled);
    }

    [Theory]
    [InlineData("""{ "concurrency": 4, "streaming_enabled": 1 }""", "llm.streaming_enabled")]
    public void Non_bool_llm_flag_is_rejected_by_field(string llm, string field)
    {
        string directory = WriteConfig(DefaultPhonon, llm: llm);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

}
