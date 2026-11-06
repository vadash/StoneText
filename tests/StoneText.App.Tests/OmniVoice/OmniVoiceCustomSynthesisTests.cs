using System.Text;
using System.Text.Json;
using StoneText.App.OmniVoice;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// Custom-voice synthesis at the provider seam: a saved pool converts with a per-chunk
/// uniform-random reference draw, and an empty or unreadable pool rejects as unusable.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class OmniVoiceCustomSynthesisTests
{
    internal static string WritePoolPackage(
        string area, string folder, string id, (string File, string Transcript)[] clips)
    {
        string directory = Path.Combine(area, folder);
        Directory.CreateDirectory(directory);
        foreach ((string file, string transcript) in clips)
        {
            File.WriteAllBytes(
                Path.Combine(directory, file), ConversionTestSupport.WavFrames(2400));
            File.WriteAllText(
                Path.Combine(directory, Path.ChangeExtension(file, ".txt")),
                transcript,
                new UTF8Encoding(false));
        }
        File.WriteAllText(
            Path.Combine(directory, "voice.json"), PoolPackageJson(id, clips), new UTF8Encoding(false));
        return directory;
    }

    internal static string PoolPackageJson(string id, (string File, string Transcript)[] clips) =>
        JsonSerializer.Serialize(new
        {
            schema_version = 1,
            id,
            provider = "omnivoice",
            name = "My Voice",
            gender = "female",
            accent = "us",
            note = "",
            built_in = false,
            clips = clips.Select((clip, index) => new
            {
                index,
                start = 0.0,
                duration = 1.0,
                transcript = clip.Transcript,
                golden = index == 0,
                file = clip.File,
            }).ToArray(),
        });

    [Fact]
    public void A_saved_pool_converts_with_a_drawn_reference_clip()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-custom-draw");
        string area = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-custom-area"), "voices", "omnivoice");
        (string File, string Transcript)[] clips =
        [
            ("clip-000000.wav", "The first pool clip."),
            ("clip-000001.wav", "The second pool clip."),
        ];
        WritePoolPackage(area, "my-voice", "my-voice", clips);
        using var provider = new OmniVoiceProvider(fixture.Options() with { CustomVoiceAreaRoot = area });

        TtsSynthesisResult result = provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("omnivoice", "my-voice"), "Hello.", fixture.Destination("custom")),
            TtsSynthesisSettings.Default,
            CancellationToken.None);

        OmniVoiceFixtureLogEntry request = Assert.Single(
            fixture.LogEntries(), entry => entry.Event == "request");
        Assert.NotNull(request.RefAudio);
        Assert.StartsWith(
            Path.Combine(area, "my-voice") + Path.DirectorySeparatorChar,
            request.RefAudio,
            StringComparison.Ordinal);
        string drawn = Path.GetFileName(request.RefAudio);
        Assert.Equal(clips.Single(clip => clip.File == drawn).Transcript, request.RefText);
        Assert.Null(request.Instruct);
    }

    [Fact]
    public void A_single_clip_pool_always_draws_that_clip()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-custom-single");
        string area = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-custom-single-area"), "voices", "omnivoice");
        WritePoolPackage(area, "solo", "solo", [("clip-000000.wav", "The only pool clip.")]);
        using var provider = new OmniVoiceProvider(fixture.Options() with { CustomVoiceAreaRoot = area });

        provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("omnivoice", "solo"), "First.", fixture.Destination("solo-one")),
            TtsSynthesisSettings.Default,
            CancellationToken.None);
        provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("omnivoice", "solo"), "Second.", fixture.Destination("solo-two")),
            TtsSynthesisSettings.Default,
            CancellationToken.None);

        string expectedAudio = Path.Combine(area, "solo", "clip-000000.wav");
        OmniVoiceFixtureLogEntry[] requests = [.. fixture.LogEntries().Where(entry => entry.Event == "request")];
        Assert.Equal(2, requests.Length);
        Assert.All(requests, request => Assert.Equal(expectedAudio, request.RefAudio));
        Assert.All(requests, request => Assert.Equal("The only pool clip.", request.RefText));
    }

    [Fact]
    public void An_empty_pool_rejects_synthesis_as_unusable()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-custom-empty");
        string area = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-custom-empty-area"), "voices", "omnivoice");
        WritePoolPackage(area, "empty-voice", "empty-voice", []);
        using var provider = new OmniVoiceProvider(fixture.Options() with { CustomVoiceAreaRoot = area });

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("omnivoice", "empty-voice"), "Hello.", fixture.Destination("empty")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.VoiceUnusable, failure.Category);
        Assert.Contains("empty-voice", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.LogPath), "a worker ran even though the pool was empty");
    }

    [Fact]
    public void A_pool_with_a_missing_clip_file_rejects_synthesis_as_unusable()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-custom-missing");
        string area = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-custom-missing-area"), "voices", "omnivoice");
        string directory = WritePoolPackage(area, "gone-voice", "gone-voice", [("clip-000000.wav", "The gone clip.")]);
        File.Delete(Path.Combine(directory, "clip-000000.wav"));
        using var provider = new OmniVoiceProvider(fixture.Options() with { CustomVoiceAreaRoot = area });

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("omnivoice", "gone-voice"), "Hello.", fixture.Destination("gone")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.VoiceUnusable, failure.Category);
        Assert.Contains("gone-voice", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.LogPath), "a worker ran even though the pool clip was gone");
    }
}
