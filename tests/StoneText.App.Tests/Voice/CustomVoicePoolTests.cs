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
}
