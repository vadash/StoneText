using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.VoiceFix;

internal static class VoiceFixProvenance
{
    public static byte[] Serialize(
        AnalysisResult analysis,
        WorkerMeasurements? measurements,
        IReadOnlyList<SourceSpan> unknownSpans)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(unknownSpans);

        var payload = new
        {
            characters = analysis.Characters.Select(row => new
            {
                character_id = row.CharacterId,
                display_name = row.DisplayName,
                passage_count = row.Spans.Count,
                aliases = row.Aliases.ToArray(),
                samples = row.Samples.ToArray(),
                spans = row.Spans.Select(span => new
                {
                    spine_index = span.SpineIndex,
                    source_href = span.SourceHref,
                    char_start = span.CharStart,
                    char_end = span.CharEnd,
                }).ToArray(),
                pronouns = row.PronounsByOriginalId.TryGetValue(
                    row.CharacterId,
                    out IReadOnlyDictionary<string, int>? counts)
                    ? counts
                    : new Dictionary<string, int>(),
            }).ToArray(),
            measurements,
            unknown_spans = unknownSpans.Select(span => new
            {
                spine_index = span.SpineIndex,
                source_href = span.SourceHref,
                char_start = span.CharStart,
                char_end = span.CharEnd,
            }).ToArray(),
        };
        return JsonSerializer.SerializeToUtf8Bytes(payload, ConversionJson.Options);
    }

    public static void RewriteResultFile(ConversionWorkTree tree, AnalysisResult corrected)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(corrected);

        byte[] bytes = Serialize(corrected, corrected.Measurements, corrected.UnknownSpans);
        AtomicFile.WriteAllBytesAtomic(tree.Analysis.ResultFile, bytes, overwrite: true);
    }
}
