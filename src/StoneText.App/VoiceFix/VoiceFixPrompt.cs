using System.Text;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;

namespace StoneText.App.VoiceFix;

internal sealed record VoiceFixUserBlock(
    string ContextLine,
    string Text,
    IReadOnlyList<VoiceFixPassage> Passages);

internal sealed record VoiceFixPassage(
    int Index, string? SpeakerId, bool IsNarrator, SourceSpan? Span = null)
{
    public string SpeakerLabel => IsNarrator ? "narrator" : SpeakerId is null ? "unknown" : SpeakerId;
}

internal static class VoiceFixPrompt
{
    public static string BuildSystemPrefix(IReadOnlyList<CharacterReview> rows)
    {
        var text = new StringBuilder();
        text.Append("<task>\n");
        text.Append("goal: reattribute dialogue speakers\n");
        text.Append("output: raw json array only [{\"i\": int passage number, \"code\": str character id}]\n");
        text.Append("absent key -> unchanged or narration passage\n");
        text.Append("example: [20] speaker=20 \"Nonsense.\" -> omit | [34] speaker=24 \"They...\" -> {\"i\": 34, \"code\": \"5\"}\n");
        text.Append("</task>\n");
        text.Append("<roster>\n");
        foreach (CharacterReview row in rows)
        {
            text.Append(row.CharacterId);
            text.Append(" = ");
            text.Append(row.DisplayName);
            text.Append(" (aliases: ");
            text.Append(string.Join(", ", row.Aliases));
            text.Append("; samples: ");
            text.Append(string.Join(" | ", row.Samples.Take(3)));
            text.Append(")\n");
        }
        text.Append("</roster>\n");
        text.Append("<rules>\n");
        text.Append("scope: dialogue passages only\n");
        text.Append("unknown narrator gaps -> never emit\n");
        text.Append("name inside quotes -> listener not speaker\n");
        text.Append("mixed paragraph with dialogue -> speaker from dialogue portion\n");
        text.Append("reply: raw json array only, no prose no fences\n");
        text.Append("code -> roster character id digits only\n");
        text.Append("</rules>");
        return text.ToString();
    }

    public static VoiceFixUserBlock BuildUserBlock(
        string bookTitle, Chapter chapter, AnalysisResult analysis)
    {
        ArgumentNullException.ThrowIfNull(bookTitle);
        ArgumentNullException.ThrowIfNull(chapter);
        ArgumentNullException.ThrowIfNull(analysis);

        var context = new StringBuilder();
        context.Append(bookTitle);
        context.Append(", Chapter ");
        context.Append(chapter.SpinePosition.ToString(System.Globalization.CultureInfo.InvariantCulture));
        context.Append('.');
        if (!string.IsNullOrWhiteSpace(chapter.Title))
        {
            context.Append(' ');
            context.Append(chapter.Title.Trim());
        }
        string contextLine = context.ToString();

        var passages = new List<VoiceFixPassage>();
        var lines = new StringBuilder(contextLine);
        IReadOnlyList<DialoguePassage> sequence = analysis.DialoguePassages();
        var spans = new List<(SourceSpan Span, string? SpeakerId, bool IsSpeakableQuote)>();
        foreach (DialoguePassage passage in sequence)
        {
            if (passage.Span.SpineIndex != chapter.SpineIndex)
            {
                continue;
            }
            bool speakable = chapter.Text.Length >= passage.Span.CharEnd
                && SynthesisChunkPlanner.IsSpeakable(chapter.Text[passage.Span.CharStart..passage.Span.CharEnd]);
            spans.Add((passage.Span, passage.CharacterId, speakable));
        }
        spans.Sort(static (left, right) => left.Span.CharStart.CompareTo(right.Span.CharStart));
        int cursor = 0;
        // The interleaving matches the synthesis planner's ordered segments: dialogue spans in
        // source order with speakable gaps between them as narrator passages. Quote-only spans
        // stay unconsumed so the surrounding narration keeps its characters, and unspeakable
        // gaps emit no passage at all, because no provider could voice them either.
        foreach ((SourceSpan span, string? speakerId, bool speakable) in spans)
        {
            int start = span.CharStart;
            int end = span.CharEnd;
            if (start < 0 || end > chapter.Text.Length || start > end)
            {
                continue;
            }
            if (!speakable)
            {
                continue;
            }
            if (start > cursor && SynthesisChunkPlanner.IsSpeakable(chapter.Text[cursor..start]))
            {
                AddPassage(lines, passages, null, true, chapter.Text[cursor..start], null);
            }
            AddPassage(lines, passages, speakerId, false, chapter.Text[start..end], span);
            cursor = end;
        }
        if (cursor < chapter.Text.Length && SynthesisChunkPlanner.IsSpeakable(chapter.Text[cursor..]))
        {
            AddPassage(lines, passages, null, true, chapter.Text[cursor..], null);
        }

        return new VoiceFixUserBlock(contextLine, lines.ToString(), passages);
    }

    private static void AddPassage(
        StringBuilder lines,
        List<VoiceFixPassage> passages,
        string? speakerId,
        bool isNarrator,
        string slice,
        SourceSpan? span)
    {
        var passage = new VoiceFixPassage(passages.Count, speakerId, isNarrator, span);
        passages.Add(passage);
        lines.Append('\n');
        lines.Append('[');
        lines.Append(passage.Index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        lines.Append("] speaker=");
        lines.Append(passage.SpeakerLabel);
        lines.Append(' ');
        lines.Append(Flatten(slice));
    }

    private static string Flatten(string slice) =>
        string.Join(' ', slice.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
