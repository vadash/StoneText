using System.Text.Json;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The shared voice-package clips reader at its own seam: hand-written voice.json roots,
/// valid arrays with lenient numerics, malformed entries as null.
/// </summary>
public sealed class VoicePackageClipsTests
{
    [Fact]
    public void Valid_clips_parse_with_lenient_defaults_for_missing_numerics()
    {
        JsonElement root = Root("""
            {
              "schema_version": 1,
              "clips": [
                {"index": 0, "start": 0.0, "duration": 6.0, "transcript": "hello world.", "golden": true, "file": "clip-000000.wav"},
                {"transcript": "the second clip.", "file": "clip-000001.wav"}
              ]
            }
            """);

        List<VoicePackageClipMetadata>? clips = VoicePackageClips.ParseClips(root);

        Assert.NotNull(clips);
        Assert.Equal(2, clips.Count);
        Assert.Equal(new VoicePackageClipMetadata(0, 0.0, 6.0, "hello world.", true, "clip-000000.wav"), clips[0]);
        Assert.Equal(new VoicePackageClipMetadata(0, 0.0, 0.0, "the second clip.", false, "clip-000001.wav"), clips[1]);
    }

    [Fact]
    public void Clip_missing_its_audio_file_is_malformed()
    {
        JsonElement root = Root("""
            {
              "schema_version": 1,
              "clips": [
                {"index": 0, "start": 0.0, "duration": 6.0, "transcript": "hello world.", "golden": true}
              ]
            }
            """);

        Assert.Null(VoicePackageClips.ParseClips(root));
    }

    [Fact]
    public void Clip_missing_its_transcript_is_malformed()
    {
        JsonElement root = Root("""
            {
              "schema_version": 1,
              "clips": [
                {"index": 0, "start": 0.0, "duration": 6.0, "golden": true, "file": "clip-000000.wav"}
              ]
            }
            """);

        Assert.Null(VoicePackageClips.ParseClips(root));
    }

    [Fact]
    public void Clip_entry_that_is_not_an_object_is_malformed()
    {
        JsonElement root = Root("""
            {
              "schema_version": 1,
              "clips": [42]
            }
            """);

        Assert.Null(VoicePackageClips.ParseClips(root));
    }

    [Fact]
    public void Missing_clips_array_is_malformed()
    {
        JsonElement root = Root("""
            {
              "schema_version": 1
            }
            """);

        Assert.Null(VoicePackageClips.ParseClips(root));
    }

    [Fact]
    public void Empty_clips_array_parses_empty()
    {
        JsonElement root = Root("""
            {
              "schema_version": 1,
              "clips": []
            }
            """);

        List<VoicePackageClipMetadata>? clips = VoicePackageClips.ParseClips(root);

        Assert.NotNull(clips);
        Assert.Empty(clips);
    }

    private static JsonElement Root(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
