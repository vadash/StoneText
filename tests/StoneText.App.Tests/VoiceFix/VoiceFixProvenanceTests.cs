using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.VoiceFix;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.VoiceFix;

public sealed class VoiceFixProvenanceTests
{
    private static AnalysisResult Corrected()
    {
        AnalysisResult analysis = AnalysisResult.FromJson(
            JsonSerializer.Serialize(new
            {
                characters = new[]
                {
                    new
                    {
                        character_id = "3",
                        display_name = "Tom",
                        passage_count = 1,
                        aliases = Array.Empty<string>(),
                        samples = Array.Empty<string>(),
                        spans = new[]
                        {
                            new { spine_index = 0, source_href = "h", char_start = 0, char_end = 5 },
                        },
                        pronouns = new Dictionary<string, int>(),
                    },
                    new
                    {
                        character_id = "12",
                        display_name = "Anna",
                        passage_count = 1,
                        aliases = Array.Empty<string>(),
                        samples = Array.Empty<string>(),
                        spans = new[]
                        {
                            new { spine_index = 0, source_href = "h", char_start = 40, char_end = 45 },
                        },
                        pronouns = new Dictionary<string, int>(),
                    },
                },
                unknown_spans = new[]
                {
                    new { spine_index = 0, source_href = "h", char_start = 60, char_end = 65 },
                },
            }),
            "voice-fix-provenance");
        var block = new VoiceFixUserBlock(
            "c",
            "t",
            [
                new(0, "3", false, new SourceSpan(0, "h", 0, 5)),
                new(1, "12", false, new SourceSpan(0, "h", 40, 45)),
                new(2, null, false, new SourceSpan(0, "h", 60, 65)),
            ]);
        return VoiceFixApplier.Apply(
            analysis,
            [new(new StoneText.App.BookProcessing.Chapter(0, "h", new string('x', 70), "T"), block, [new(2, "3")])]);
    }

    [Fact]
    public void Rewrite_uses_one_atomic_overwrite_in_the_loader_shape()
    {
        string root = WorkPaths.NewCaseDirectory("voice-fix-provenance");
        ConversionWorkTree tree = ConversionWorkTree.Open(Path.Combine(root, "work"));
        Directory.CreateDirectory(tree.AnalysisDirectory);
        AnalysisResult corrected = Corrected();

        VoiceFixProvenance.RewriteResultFile(tree, corrected);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(tree.Analysis.ResultFile));
        JsonElement rootElement = document.RootElement;
        Assert.Equal(2, rootElement.GetProperty("characters").EnumerateArray().Count());
        Assert.Empty(rootElement.GetProperty("unknown_spans").EnumerateArray());
        Assert.Equal(
            2,
            rootElement.GetProperty("characters").EnumerateArray()
                .Single(character => character.GetProperty("character_id").GetString() == "3")
                .GetProperty("spans").EnumerateArray().Count());
        AnalysisResult roundTripped = AnalysisResult.FromJson(
            File.ReadAllText(tree.Analysis.ResultFile),
            tree.Analysis.ResultFile);
        Assert.Equal(
            corrected.Characters.SelectMany(row => row.Spans.Select(span => span.CharStart)).OrderBy(start => start),
            roundTripped.Characters.SelectMany(row => row.Spans.Select(span => span.CharStart)).OrderBy(start => start));
        Assert.Empty(roundTripped.UnknownSpans);
    }
}