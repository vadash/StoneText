using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The custom voice pool at its draw seam: a real package folder, a malformed clip entry
/// draws nothing.
/// </summary>
public sealed class CustomVoicePoolTests
{
    [Fact]
    public void Pool_draw_avoids_the_excluded_clip_and_keeps_its_only_clip()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-pool-exclude");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator"
            }
            """);
        string first = Path.Combine(directory, "clip-000001.wav");
        string second = Path.Combine(directory, "clip-000002.wav");
        foreach ((string path, string text) in new[] { (first, "First."), (second, "Second.") })
        {
            File.WriteAllBytes(path, Pcm16Wav.Encode(new short[240]));
            File.WriteAllText(Path.ChangeExtension(path, ".txt"), text);
        }
        var voice = new VoiceReference("omnivoice", "narrator");
        var pool = new CustomVoicePool(area);

        Assert.True(pool.TryDraw(voice, out CustomVoiceReferenceClip? clip, first));
        Assert.Equal(second, clip!.AudioPath);
        Assert.True(pool.TryDraw(voice, out clip, second));
        Assert.Equal(first, clip!.AudioPath);

        File.Delete(second);
        File.Delete(Path.ChangeExtension(second, ".txt"));
        Assert.True(pool.TryDraw(voice, out clip, first));
        Assert.Equal(first, clip!.AudioPath);
    }

    [Fact]
    public void Pool_with_a_malformed_clip_entry_draws_nothing()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-pool-bad-clips");
        string directory = Path.Combine(area, "my-voice");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 1,
              "clips": [
                {"index": 0, "file": "clip-000000.wav"}
              ]
            }
            """);

        Assert.False(new CustomVoicePool(area).TryDraw(new VoiceReference("omnivoice", "my-voice"), out CustomVoiceReferenceClip? clip));
        Assert.Null(clip);
    }

    [Fact]
    public void Schema_1_pool_draws_filesystem_audio_with_sidecar_text()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-pool-sidecar");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 1,
              "id": "legacy-id",
              "provider": "omnivoice",
              "name": "Narrator",
              "clips": [{"file": "clip-000007.wav", "transcript": "ignored"}]
            }
            """);
        string audio = Path.Combine(directory, "clip-000002.wav");
        File.WriteAllBytes(audio, Pcm16Wav.Encode(new short[240]));
        File.WriteAllText(Path.Combine(directory, "clip-000002.txt"), "Hello.");
        File.WriteAllBytes(Path.Combine(directory, "clip-000007.wav"), [1, 2, 3]);

        Assert.True(new CustomVoicePool(area).TryDraw(new VoiceReference("omnivoice", "narrator"), out CustomVoiceReferenceClip? clip));
        Assert.Equal(audio, clip!.AudioPath);
        Assert.Equal("Hello.", clip.Transcript);
    }

    [Fact]
    public void Schema_2_pool_draws_filesystem_audio_with_sidecar_text()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-pool-schema-two");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator"
            }
            """);
        string audio = Path.Combine(directory, "clip-000002.wav");
        File.WriteAllBytes(audio, Pcm16Wav.Encode(new short[240]));
        File.WriteAllText(Path.Combine(directory, "clip-000002.txt"), "Hello.");

        Assert.True(new CustomVoicePool(area).TryDraw(new VoiceReference("omnivoice", "narrator"), out CustomVoiceReferenceClip? clip));
        Assert.Equal(audio, clip!.AudioPath);
        Assert.Equal("Hello.", clip.Transcript);
    }
}
