using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>The remembered-voice rejection and import-keep rules of the config contract.</summary>
public sealed partial class ConfigStoreTests
{
    [Theory]
    [InlineData("""[ { "role": "character", "provider": "edge", "voice_id": "x" } ]""", "remembered_voices[0].role")]
    [InlineData("""[ { "role": "narrator", "provider": "", "voice_id": "x" } ]""", "remembered_voices[0].provider")]
    [InlineData("""[ { "role": "narrator", "provider": "edge" } ]""", "remembered_voices[0].voice_id")]
    [InlineData("""[ 5 ]""", "remembered_voices[0] must be an object")]
    [InlineData("""{ "role": "narrator" }""", "remembered_voices must be an array")]
    [InlineData("""[ { "role": "narrator", "provider": "edge", "voice_id": "x" }, { "role": "narrator", "provider": "edge", "voice_id": "y" } ]""", "remembered_voices[1].role repeats")]
    [InlineData("""[ { "role": "narrator", "provider": "edge", "voice_id": "x" }, { "role": "fallback-male", "provider": "edge", "voice_id": "x" } ]""", "remembered_voices[1] repeats")]
    public void An_invalid_remembered_voice_record_is_refused_by_field(string remembered, string field)
    {
        string directory = WriteConfig(DefaultPhonon, remembered: remembered);

        BootstrapFailedException error = Assert.Throws<BootstrapFailedException>(() => ConfigStore.Load(directory));

        Assert.Contains(field, error.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(directory, "config.json"), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_keeps_the_current_remembered_voices_when_the_array_is_invalid()
    {
        string directory = WorkPaths.NewCaseDirectory("config-store-import-bad-remembered");
        AppConfig current = ValidConfig(directory) with
        {
            RememberedVoices = [new RememberedVoice("narrator", "edge", "en-US-AvaNeural")],
        };
        const string json =
            """
            {
              "remembered_voices": [ { "role": "character", "provider": "edge", "voice_id": "x" } ]
            }
            """;

        ConfigImport imported = ConfigStore.Import(json, current);

        Assert.Equal(0, imported.Applied);
        Assert.Equal(13, imported.Kept);
        Assert.Equal(current.RememberedVoices, imported.Config.RememberedVoices);
    }
}
