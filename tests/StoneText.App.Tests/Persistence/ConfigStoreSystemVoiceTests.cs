using StoneText.App.Persistence;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The remembered System voice in config.json: the role key validates like narrator and
/// unknown-speaker, and a document without the entry keeps loading with no system voice.
/// </summary>
public sealed class ConfigStoreSystemVoiceTests
{
    private static string ConfigWithRemembered(string rememberedVoicesJson)
    {
        const string shape =
            """{ "schema_version": 8, "data_root": "", "edge": { "concurrency": 8 }, "phonon": { "device": "cpu", "cpu_threads": -1, "gpu_requests": 1 }, "omnivoice": { "gpu_requests": 1 }, "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 280, "paragraph_gap_ms": 650, "chapter_gap_ms": 1500, "heading_gap_ms": 1200, "scene_break_gap_ms": 2000, "role_switch_gap_ms": 180 }, "log": { "level": "error" }, "voices": [], "remembered_voices": __REMEMBERED__, "llm": { "concurrency": 4, "streaming_enabled": false }, "stt": { "batch_size": 4, "pause_split_ms": 800, "top_speakers": 5, "min_clips_per_speaker": 5, "max_clips_per_speaker": 50 }, "verify_synthesis": "flagged" }""";
        return shape.Replace("__REMEMBERED__", rememberedVoicesJson, StringComparison.Ordinal);
    }

    private static AppConfig Load(string configJson)
    {
        string directory = Path.Combine(Path.GetTempPath(), "stonetext-config-sys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "config.json"), configJson);
            return ConfigStore.Load(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_remembered_system_voice_loads()
    {
        AppConfig config = Load(ConfigWithRemembered(
            """[ { "role": "system", "provider": "edge", "voice_id": "en-US-SystemNeural" } ]"""));

        RememberedVoice remembered = Assert.Single(config.RememberedVoices);
        Assert.Equal("system", remembered.RoleKey);
        Assert.Equal("en-US-SystemNeural", remembered.VoiceId);
    }

    [Fact]
    public void A_config_without_a_system_voice_loads_without_one()
    {
        AppConfig config = Load(ConfigWithRemembered("[]"));

        Assert.Empty(config.RememberedVoices);
    }
}
