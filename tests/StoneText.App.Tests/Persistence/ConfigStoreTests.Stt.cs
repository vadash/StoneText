using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>The five STT settings load their documented defaults when the optional section is absent.</summary>
/// </summary>
public sealed partial class ConfigStoreTests
{
    [Fact]
    public void Stt_settings_load_their_defaults_when_the_section_is_absent()
    {
        string directory = WriteConfig(DefaultPhonon);

        AppConfig config = ConfigStore.Load(directory);

        Assert.Equal(4, config.SttBatchSize);
        Assert.Equal(800, config.SpeakerPauseSplitMs);
        Assert.Equal(5, config.TopSpeakers);
        Assert.Equal(5, config.MinClipsPerSpeaker);
        Assert.Equal(50, config.MaxClipsPerSpeaker);
    }
}
