using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The one accent decision behind both automatic casting and the voice picker: a selection
/// allows exactly the accent buckets it enables, and every accent outside US and UK follows the
/// other-accent flag.
/// </summary>
public sealed class AccentSelectionTests
{
    [Theory]
    [InlineData(true, true, true, VoiceAccent.Us, true)]
    [InlineData(true, true, true, VoiceAccent.Uk, true)]
    [InlineData(true, true, true, VoiceAccent.Unknown, true)]
    [InlineData(true, false, false, VoiceAccent.Us, true)]
    [InlineData(true, false, false, VoiceAccent.Uk, false)]
    [InlineData(true, false, false, VoiceAccent.Unknown, false)]
    [InlineData(false, true, false, VoiceAccent.Us, false)]
    [InlineData(false, true, false, VoiceAccent.Uk, true)]
    [InlineData(false, true, false, VoiceAccent.Unknown, false)]
    [InlineData(false, true, true, VoiceAccent.Us, false)]
    [InlineData(false, true, true, VoiceAccent.Uk, true)]
    [InlineData(false, true, true, VoiceAccent.Unknown, true)]
    [InlineData(false, false, true, VoiceAccent.Us, false)]
    [InlineData(false, false, true, VoiceAccent.Uk, false)]
    [InlineData(false, false, true, VoiceAccent.Unknown, true)]
    [InlineData(true, true, false, VoiceAccent.Us, true)]
    [InlineData(true, true, false, VoiceAccent.Uk, true)]
    public void Allows_only_the_enabled_accent_buckets(
        bool us, bool uk, bool other, VoiceAccent accent, bool expected)
    {
        var selection = new AccentSelection(us, uk, other);

        Assert.Equal(expected, selection.Allows(accent));
    }
}
