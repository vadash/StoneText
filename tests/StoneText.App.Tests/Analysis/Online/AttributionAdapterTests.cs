using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The attribution adapter at the online-analysis seam: sentence indices map to exact splitter
/// spans in order, overlap lines never take a speaker, unknown codes become narrator, and the
/// System voice passes through.
/// </summary>
public sealed class AttributionAdapterTests
{
    [Fact]
    public void Adapter_maps_sentence_indices_to_exact_splitter_spans_in_order()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "\"Hello Bob,\" said Alice. \"Hi Alice,\" replied Bob.");

        IReadOnlyDictionary<string, IReadOnlyList<SourceSpan>> attribution =
            AttributionAdapter.AttachSpeakers(sentences, new Dictionary<int, string> { [0] = "Alice", [1] = "Bob" });

        Assert.Equal([sentences[0].Span], attribution["Alice"].ToArray());
        Assert.Equal([sentences[1].Span], attribution["Bob"].ToArray());
    }

    [Fact]
    public void Overlap_lines_never_take_a_speaker()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("First here. Second here.");

        IReadOnlyDictionary<string, IReadOnlyList<SourceSpan>> attribution =
            AttributionAdapter.AttachSpeakers(
                sentences,
                new Dictionary<int, string> { [-1] = "Alice", [0] = "Bob", [5] = "Alice" });

        Assert.Single(attribution);
        Assert.Equal([sentences[0].Span], attribution["Bob"].ToArray());
    }

    [Fact]
    public void Unknown_speaker_code_becomes_narrator()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("First here. Second here.");

        IReadOnlyDictionary<string, IReadOnlyList<SourceSpan>> attribution =
            AttributionAdapter.AttachSpeakers(
                sentences,
                new Dictionary<int, string> { [0] = "Carol", [1] = "Bob" },
                codeToName: new Dictionary<string, string> { ["Bob"] = "Bob" });

        Assert.Equal([sentences[1].Span], attribution["Bob"].ToArray());
        Assert.Equal([sentences[0].Span], attribution["narrator"].ToArray());
    }

    [Fact]
    public void Multi_sentence_ordering_keeps_source_order_per_character()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences(
            "One here. Two here. Three here.");

        IReadOnlyDictionary<string, IReadOnlyList<SourceSpan>> attribution =
            AttributionAdapter.AttachSpeakers(
                sentences,
                new Dictionary<int, string> { [2] = "Alice", [0] = "Alice", [1] = "Bob" });

        Assert.Equal([sentences[0].Span, sentences[2].Span], attribution["Alice"].ToArray());
        Assert.Equal([sentences[1].Span], attribution["Bob"].ToArray());
    }

    [Fact]
    public void System_voice_passes_through_to_the_adapter_output()
    {
        IReadOnlyList<SplitSentence> sentences = SentenceSplitter.SplitIntoSentences("[Level up!] One here.");

        IReadOnlyDictionary<string, IReadOnlyList<SourceSpan>> attribution =
            AttributionAdapter.AttachSpeakers(sentences, new Dictionary<int, string> { [0] = "System", [1] = "Alice" });

        Assert.Equal([sentences[0].Span], attribution["System"].ToArray());
        Assert.Equal([sentences[1].Span], attribution["Alice"].ToArray());
    }
}
