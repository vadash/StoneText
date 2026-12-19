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
    public void Synthesis_selection_pins_the_golden_clip_and_rotates_on_retries()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-select-golden");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator",
              "golden_clip": "clip-000001.wav"
            }
            """);
        string first = WriteClip(directory, "clip-000000", "First.");
        string second = WriteClip(directory, "clip-000001", "Second.");
        string third = WriteClip(directory, "clip-000002", "Third.");
        var voice = new VoiceReference("omnivoice", "narrator");
        var pool = new CustomVoicePool(area);

        Assert.True(pool.TrySelectForSynthesis(voice, 0, out CustomVoiceReferenceClip? clip));
        Assert.Equal(second, clip!.AudioPath);
        Assert.True(pool.TrySelectForSynthesis(voice, 1, out clip));
        Assert.Equal(first, clip!.AudioPath);
        Assert.True(pool.TrySelectForSynthesis(voice, 2, out clip));
        Assert.Equal(third, clip!.AudioPath);
        Assert.True(pool.TrySelectForSynthesis(voice, -1, out clip));
        Assert.Equal(second, clip!.AudioPath);
    }

    [Fact]
    public void Synthesis_selection_falls_back_when_golden_clip_is_absent_or_missing()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-select-fallback");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 1,
              "provider": "omnivoice",
              "name": "Narrator"
            }
            """);
        string first = WriteClip(directory, "clip-000000", "First.");
        string second = WriteClip(directory, "clip-000001", "Second.");
        var voice = new VoiceReference("omnivoice", "narrator");
        var pool = new CustomVoicePool(area);

        Assert.True(pool.TrySelectForSynthesis(voice, 0, out CustomVoiceReferenceClip? clip));
        Assert.Equal(first, clip!.AudioPath);
        Assert.True(pool.TrySelectForSynthesis(voice, 1, out clip));
        Assert.Equal(second, clip!.AudioPath);

        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator",
              "golden_clip": "clip-999999.wav"
            }
            """);
        File.SetLastWriteTimeUtc(Path.Combine(directory, "voice.json"), new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        Assert.True(pool.TrySelectForSynthesis(voice, 0, out clip));
        Assert.Equal(first, clip!.AudioPath);
        Assert.True(pool.TrySelectForSynthesis(voice, 1, out clip));
        Assert.Equal(second, clip!.AudioPath);
    }

    [Fact]
    public void Synthesis_selection_ignores_an_unusable_golden_clip()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-select-unusable-golden");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator",
              "golden_clip": "clip-000001.wav"
            }
            """);
        string first = WriteClip(directory, "clip-000000", "First.");
        File.WriteAllBytes(Path.Combine(directory, "clip-000001.wav"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(directory, "clip-000001.txt"), "Broken.");
        string third = WriteClip(directory, "clip-000002", "Third.");
        var voice = new VoiceReference("omnivoice", "narrator");
        var pool = new CustomVoicePool(area);

        Assert.True(pool.TrySelectForSynthesis(voice, 0, out CustomVoiceReferenceClip? clip));
        Assert.Equal(first, clip!.AudioPath);
        Assert.True(pool.TrySelectForSynthesis(voice, 1, out clip));
        Assert.Equal(third, clip!.AudioPath);
    }

    [Fact]
    public void Synthesis_selection_keeps_a_single_clip_pool_for_every_attempt()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-select-single");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator",
              "golden_clip": "clip-000000.wav"
            }
            """);
        string only = WriteClip(directory, "clip-000000", "Only.");
        var voice = new VoiceReference("omnivoice", "narrator");
        var pool = new CustomVoicePool(area);

        Assert.True(pool.TrySelectForSynthesis(voice, 0, out CustomVoiceReferenceClip? clip));
        Assert.Equal(only, clip!.AudioPath);
        Assert.True(pool.TrySelectForSynthesis(voice, 1, out clip));
        Assert.Equal(only, clip!.AudioPath);
    }

    private static string WriteClip(string directory, string stem, string transcript)
    {
        string path = Path.Combine(directory, stem + ".wav");
        File.WriteAllBytes(path, Pcm16Wav.Encode(new short[240]));
        File.WriteAllText(Path.Combine(directory, stem + ".txt"), transcript);
        return path;
    }

    [Fact]
    public void Pool_draw_reuses_the_cached_package_until_a_file_changes()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-pool-cache");
        string directory = Path.Combine(area, "narrator");
        Directory.CreateDirectory(directory);
        string metadata = Path.Combine(directory, "voice.json");
        File.WriteAllText(metadata, """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator"
            }
            """);
        string audio = Path.Combine(directory, "clip-000001.wav");
        string transcript = Path.ChangeExtension(audio, ".txt");
        File.WriteAllBytes(audio, Pcm16Wav.Encode(new short[240]));
        File.WriteAllText(transcript, "First.");
        var voice = new VoiceReference("omnivoice", "narrator");
        var pool = new CustomVoicePool(area);

        Assert.True(pool.TryDraw(voice, out CustomVoiceReferenceClip? clip));
        Assert.Equal("First.", clip!.Transcript);

        using (new FileStream(metadata, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.True(pool.TryDraw(voice, out CustomVoiceReferenceClip? cached));
            Assert.Equal(audio, cached!.AudioPath);
            Assert.Equal("First.", cached.Transcript);
        }

        File.WriteAllText(transcript, "Edited.");
        File.SetLastWriteTimeUtc(transcript, new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Assert.True(pool.TryDraw(voice, out clip));
        Assert.Equal("Edited.", clip!.Transcript);
    }

    [Fact]
    public void Pool_draw_sees_a_clip_added_or_removed_after_the_first_draw()
    {
        string area = WorkPaths.NewCaseDirectory("custom-voice-pool-add-remove");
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
        File.WriteAllBytes(first, Pcm16Wav.Encode(new short[240]));
        File.WriteAllText(Path.ChangeExtension(first, ".txt"), "First.");
        var voice = new VoiceReference("omnivoice", "narrator");
        var pool = new CustomVoicePool(area);
        Assert.True(pool.TryDraw(voice, out CustomVoiceReferenceClip? clip));
        Assert.Equal(first, clip!.AudioPath);

        string second = Path.Combine(directory, "clip-000002.wav");
        File.WriteAllBytes(second, Pcm16Wav.Encode(new short[240]));
        File.WriteAllText(Path.ChangeExtension(second, ".txt"), "Second.");
        Assert.True(pool.TryDraw(voice, out clip, first));
        Assert.Equal(second, clip!.AudioPath);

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
