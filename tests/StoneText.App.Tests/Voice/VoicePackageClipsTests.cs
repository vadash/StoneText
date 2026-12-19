using System.Text;
using System.Text.Json;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>The shared filesystem voice folder reader through real folders.</summary>
public sealed class VoicePackageClipsTests
{
    [Fact]
    public void Worked_folder_reads_two_rows_with_header_durations_and_one_missing_transcript()
    {
        string area = WorkPaths.NewCaseDirectory("voice-clips-worked");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 1,
              "id": "narrator-v2",
              "provider": "edge",
              "name": "Narrator",
              "gender": "female",
              "accent": "us",
              "note": "A warm voice.",
              "clips": [{"file": "clip-000000.wav", "transcript": "ignored"}]
            }
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000002.wav"), Pcm16Wav.Encode(new short[4800]));
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Hello.");
        File.WriteAllBytes(Path.Combine(folder, "clip-000007.wav"), Pcm16Wav.Encode(new short[9600]));

        VoicePackageReadResult package = VoicePackageClips.Read(folder);

        Assert.NotNull(package.Metadata);
        Assert.Equal(1, package.Metadata.SchemaVersion);
        Assert.Equal(
            ["clip-000002", "clip-000007"],
            package.Clips.Select(clip => Path.GetFileNameWithoutExtension(clip.WavPath)));
        Assert.Equal([0.2, 0.4], package.Clips.Select(clip => clip.DurationSeconds));
        VoicePackageFolderClip first = package.Clips[0];
        VoicePackageFolderClip second = package.Clips[1];
        Assert.Equal("Hello.", first.Transcript);
        Assert.Null(second.Transcript);
        Assert.True(first.IsUsable);
        Assert.False(second.IsUsable);
        Assert.Null(first.ProblemReason);
        Assert.Contains("clip-000007.wav", second.ProblemReason, StringComparison.Ordinal);
        Assert.Contains("clip-000007.txt", second.ProblemReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Natural_filename_order_places_clip_10_after_clip_2()
    {
        string area = WorkPaths.NewCaseDirectory("voice-clips-natural");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "edge",
              "name": "Narrator"
            }
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000010.wav"), Pcm16Wav.Encode(new short[2400]));
        File.WriteAllText(Path.Combine(folder, "clip-000010.txt"), "Ten.");
        File.WriteAllBytes(Path.Combine(folder, "clip-000002.wav"), Pcm16Wav.Encode(new short[2400]));
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Two.");

        VoicePackageReadResult package = VoicePackageClips.Read(folder);

        Assert.Equal(
            ["clip-000002.wav", "clip-000010.wav"],
            package.Clips.Select(clip => Path.GetFileName(clip.WavPath)));
    }

    [Fact]
    public void Transcript_only_entries_are_unusable_without_audio()
    {
        string area = WorkPaths.NewCaseDirectory("voice-clips-orphan-text");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "edge",
              "name": "Narrator"
            }
            """);
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Hello.");

        VoicePackageReadResult package = VoicePackageClips.Read(folder);

        VoicePackageFolderClip clip = Assert.Single(package.Clips);
        Assert.Null(clip.WavPath);
        Assert.Equal("Hello.", clip.Transcript);
        Assert.False(clip.IsUsable);
        Assert.Contains("clip-000002.wav", clip.ProblemReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Unreadable_wav_entries_are_unusable_but_do_not_hide_metadata()
    {
        string area = WorkPaths.NewCaseDirectory("voice-clips-bad-audio");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "edge",
              "name": "Narrator"
            }
            """);
        File.WriteAllBytes(Path.Combine(folder, "clip-000002.wav"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(folder, "clip-000002.txt"), "Hello.");

        VoicePackageReadResult package = VoicePackageClips.Read(folder);

        Assert.NotNull(package.Metadata);
        VoicePackageFolderClip clip = Assert.Single(package.Clips);
        Assert.Equal("Hello.", clip.Transcript);
        Assert.Null(clip.DurationSeconds);
        Assert.False(clip.IsUsable);
        Assert.Contains("clip-000002.wav", clip.ProblemReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_two_letter_accent_is_kept_verbatim_while_us_and_uk_still_normalize()
    {
        VoicePackageMetadata french = Parse("FR");
        VoicePackageMetadata american = Parse("us");
        VoicePackageMetadata british = Parse("UK");
        VoicePackageMetadata unmarked = Parse("zz");

        Assert.Equal("FR", french.AccentCode);
        Assert.Equal(VoiceAccent.Unknown, french.Accent);
        Assert.Null(american.AccentCode);
        Assert.Equal(VoiceAccent.Us, american.Accent);
        Assert.Equal(VoiceAccent.Uk, british.Accent);
        Assert.Null(unmarked.AccentCode);
        Assert.Equal(VoiceAccent.Unknown, unmarked.Accent);
    }

    [Fact]
    public void Serialization_writes_the_raw_code_or_the_enum_word_and_no_other_keys()
    {
        byte[] french = VoicePackageMetadataJson.Serialize(
            new VoicePackageMetadata(2, "phonon", "Cherie", VoiceGender.Female, VoiceAccent.Unknown, "Note.", "FR"));
        byte[] american = VoicePackageMetadataJson.Serialize(
            new VoicePackageMetadata(2, "edge", "Narrator", VoiceGender.Female, VoiceAccent.Us, "Note."));

        using JsonDocument frenchJson = JsonDocument.Parse(french);
        Assert.Equal("FR", frenchJson.RootElement.GetProperty("accent").GetString());
        Assert.Equal(
            ["accent", "gender", "name", "note", "provider", "schema_version"],
            frenchJson.RootElement.EnumerateObject().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal));

        using JsonDocument americanJson = JsonDocument.Parse(american);
        Assert.Equal("us", americanJson.RootElement.GetProperty("accent").GetString());

        // The codec round-trips: what it writes, it reads back the same.
        VoicePackageMetadata reread = VoicePackageMetadataJson.Parse(french);
        Assert.Equal("FR", reread.AccentCode);
        Assert.Equal(VoiceAccent.Unknown, reread.Accent);
    }

    [Fact]
    public void Golden_clip_round_trips_through_the_codec()
    {
        byte[] bytes = VoicePackageMetadataJson.Serialize(
            new VoicePackageMetadata(
                2, "omnivoice", "Narrator", VoiceGender.Female, VoiceAccent.Us, "Note.", GoldenClip: "clip-000001.wav"));

        using JsonDocument json = JsonDocument.Parse(bytes);
        Assert.Equal("clip-000001.wav", json.RootElement.GetProperty("golden_clip").GetString());
        VoicePackageMetadata reread = VoicePackageMetadataJson.Parse(bytes);
        Assert.Equal("clip-000001.wav", reread.GoldenClip);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nested/clip-000001.wav")]
    [InlineData("nested\\clip-000001.wav")]
    [InlineData("clip-000001.wav:stream")]
    public void Blank_or_unsafe_golden_clip_values_parse_as_null(string goldenClip)
    {
        string json = $$"""
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator",
              "golden_clip": {{JsonSerializer.Serialize(goldenClip)}}
            }
            """;

        VoicePackageMetadata metadata = VoicePackageMetadataJson.Parse(Encoding.UTF8.GetBytes(json));

        Assert.Null(metadata.GoldenClip);
    }

    private static VoicePackageMetadata Parse(string accent)
    {
        string json = $$"""
            {
              "schema_version": 2,
              "provider": "phonon",
              "name": "A voice",
              "gender": "female",
              "accent": "{{accent}}",
              "note": "A note."
            }
            """;
        return VoicePackageMetadataJson.Parse(Encoding.UTF8.GetBytes(json));
    }
}
