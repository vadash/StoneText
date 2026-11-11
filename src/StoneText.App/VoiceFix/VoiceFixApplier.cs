using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.VoiceFix;

internal sealed record VoiceFixAppliedBlock(
    Chapter Chapter,
    VoiceFixUserBlock Block,
    IReadOnlyList<VoiceFixCorrection> Corrections);

internal static class VoiceFixApplier
{
    public static AnalysisResult Apply(AnalysisResult analysis, IReadOnlyList<VoiceFixAppliedBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(blocks);

        var moves = new Dictionary<SourceSpan, string>();
        foreach (VoiceFixAppliedBlock applied in blocks)
        {
            ArgumentNullException.ThrowIfNull(applied);
            BindBlock(analysis, applied, moves);
        }
        if (moves.Count == 0)
        {
            return analysis;
        }

        var owned = analysis.Characters.ToDictionary(
            row => row.CharacterId,
            row => row.Spans.ToList(),
            StringComparer.Ordinal);
        var remaining = new HashSet<SourceSpan>(analysis.UnknownSpans);
        var changed = false;
        foreach ((SourceSpan span, string target) in moves)
        {
            if (!owned.TryGetValue(target, out List<SourceSpan>? targetSpans) || targetSpans.Contains(span))
            {
                continue;
            }
            bool found = remaining.Remove(span);
            foreach (List<SourceSpan> spans in owned.Values)
            {
                found |= spans.Remove(span);
            }
            if (!found)
            {
                continue;
            }
            targetSpans.Add(span);
            changed = true;
        }
        if (!changed)
        {
            return analysis;
        }

        return RoundTrip(analysis, owned, remaining);
    }

    private static AnalysisResult RoundTrip(
        AnalysisResult analysis,
        Dictionary<string, List<SourceSpan>> owned,
        HashSet<SourceSpan> remaining)
    {
        var rows = analysis.Characters.Select(row =>
        {
            List<SourceSpan> spans = owned[row.CharacterId];
            spans.Sort(static (left, right) =>
                left.SpineIndex != right.SpineIndex
                    ? left.SpineIndex.CompareTo(right.SpineIndex)
                    : left.CharStart != right.CharStart
                        ? left.CharStart.CompareTo(right.CharStart)
                        : left.CharEnd.CompareTo(right.CharEnd));
            return row with
            {
                Spans = spans.ToArray(),
                PassageCount = spans.Count,
            };
        });
        return analysis.WithCharacters(rows, [.. remaining]);
    }

    private static void BindBlock(
        AnalysisResult analysis,
        VoiceFixAppliedBlock applied,
        Dictionary<SourceSpan, string> moves)
    {
        List<DialoguePassage> chapter = analysis.DialoguePassages()
            .Where(passage => passage.Span.SpineIndex == applied.Chapter.SpineIndex)
            .OrderBy(passage => passage.Span.CharStart)
            .ThenBy(passage => passage.Span.CharEnd)
            .ToList();
        var roster = new HashSet<string>(
            analysis.Characters.Select(row => row.CharacterId),
            StringComparer.Ordinal);
        foreach (VoiceFixCorrection correction in LastByIndex(applied.Corrections))
        {
            if (correction.Index < 0
                || correction.Index >= applied.Block.Passages.Count
                || !roster.Contains(correction.Code))
            {
                continue;
            }
            VoiceFixPassage line = applied.Block.Passages[correction.Index];
            if (line.IsNarrator)
            {
                continue;
            }
            int dialogue = applied.Block.Passages
                .Take(correction.Index)
                .Count(candidate => !candidate.IsNarrator);
            if (dialogue >= chapter.Count)
            {
                continue;
            }
            DialoguePassage passage = chapter[dialogue];
            if (string.Equals(passage.CharacterId, correction.Code, StringComparison.Ordinal))
            {
                continue;
            }
            moves[passage.Span] = correction.Code;
        }
    }

    private static List<VoiceFixCorrection> LastByIndex(IReadOnlyList<VoiceFixCorrection> corrections)
    {
        var winners = new Dictionary<int, VoiceFixCorrection>();
        var order = new List<int>();
        foreach (VoiceFixCorrection correction in corrections)
        {
            if (!winners.ContainsKey(correction.Index))
            {
                order.Add(correction.Index);
            }
            winners[correction.Index] = correction;
        }
        return order.Select(index => winners[index]).ToList();
    }
}
