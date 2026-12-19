using StoneText.App.Conversion;
using StoneText.App.Text;
using Xunit;

namespace StoneText.App.Tests.Conversion;

public sealed partial class ChunkPlannerTests
{
    [Theory]
    [InlineData("https://discord.gg/t2gPEt3")]
    [InlineData("Discord: https://discord.gg/t2gPEt3")]
    [InlineData("Discord: https://discord.gg/abc.")]
    [InlineData("Patreon: https://patreon.com/someone")]
    public void A_url_only_paragraph_emits_no_chunk(string text)
    {
        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.Empty(chunks);
    }

    [Fact]
    public void A_mixed_paragraph_with_a_url_line_still_speaks_its_words()
    {
        const string text = "Hello world.\n\nhttps://example.com/path\n\nMore text here.";

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, chunk =>
            Assert.True(SynthesisChunkPlanner.IsSpeakable(SpeechText.ForProvider(chunk.Text))));
        Assert.Contains("Hello world.", string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.Contains("More text here.", string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void Every_planned_chunk_has_a_speakable_speech_form()
    {
        const string text = "Visit https://example.com/path now.\n\nDiscord: https://discord.gg/abc";

        IReadOnlyList<SynthesisChunk> chunks = Plan(text);

        Assert.All(chunks, chunk =>
            Assert.True(SynthesisChunkPlanner.IsSpeakable(SpeechText.ForProvider(chunk.Text))));
    }
}
