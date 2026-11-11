using System.Text;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;

namespace StoneText.App.VoiceFix;

internal sealed record VoiceFixUserBlock(
    string ContextLine,
    string Text,
    IReadOnlyList<VoiceFixPassage> Passages,
    IReadOnlyList<VoiceFixPassage>? OverlapPassages = null)
{
    /// <summary>The previous block's trailing reading-context passages, indexed below zero.</summary>
    public IReadOnlyList<VoiceFixPassage> Overlap => OverlapPassages ?? [];
}

internal sealed record VoiceFixPassage(
    int Index, string? SpeakerId, bool IsNarrator, SourceSpan? Span = null, string Text = "")
{
    public string SpeakerLabel => IsNarrator ? "narrator" : SpeakerId is null ? "unknown" : SpeakerId;
}

/// <summary>
/// One speakable unit of a chapter in source order: a dialogue span or the narration between
/// dialogue spans. Unspeakable gaps and quote-only spans emit no unit, matching the synthesis
/// planner's ordered segments.
/// </summary>
internal sealed record VoiceFixSegment(int Start, int End, string? SpeakerId, bool IsNarrator)
{
    public bool IsDialogue => !IsNarrator;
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
            text.Append(row.Aliases.Count == 0 ? "" : string.Join(", ", row.Aliases));
            text.Append("; samples: ");
            text.Append(string.Join(
                " | ",
                row.Samples.Take(3).Select(sample => Flatten(sample))));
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

    /// <summary>
    /// The Settings probe's fixed request inputs: a two-passage dialogue-only chapter and a two-id
    /// roster, rendered by the same builders a pass uses so the probe proves the real wire shape.
    /// The block carries no narrator passage, so a reply can correct both read-only passages.
    /// </summary>
    public static (string SystemPrefix, VoiceFixUserBlock Block, IReadOnlySet<string> Roster) BuildProbe()
    {
        const string text = "\"Hello there,\" said Tom. \"I am fine,\" said Anna.";
        const string firstQuote = "\"Hello there,\"";
        const string secondQuote = "\"I am fine,\"";
        int firstStart = text.IndexOf(firstQuote, StringComparison.Ordinal);
        int secondStart = text.IndexOf(secondQuote, StringComparison.Ordinal);
        var chapter = new Chapter(0, "probe.xhtml", text, "Probe");
        var own = new List<VoiceFixSegment>
        {
            new(firstStart, firstStart + firstQuote.Length, "1", false),
            new(secondStart, secondStart + secondQuote.Length, "2", false),
        };
        var rows = new List<CharacterReview>
        {
            ProbeRow("1", "Tom"),
            ProbeRow("2", "Anna"),
        };
        return (
            BuildSystemPrefix(rows),
            RenderUserBlock("LLM probe", chapter, own),
            new HashSet<string>(["1", "2"]));
    }

    private static CharacterReview ProbeRow(string id, string displayName) =>
        new(
            id,
            displayName,
            1,
            [],
            [],
            [],
            [id],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, CastingPreference>());

    public static VoiceFixUserBlock BuildUserBlock(
        string bookTitle, Chapter chapter, AnalysisResult analysis) =>
        RenderUserBlock(bookTitle, chapter, BuildSegments(chapter, analysis));

    public static string BuildContextLine(string bookTitle, Chapter chapter)
    {
        ArgumentNullException.ThrowIfNull(bookTitle);
        ArgumentNullException.ThrowIfNull(chapter);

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
        return context.ToString();
    }

    /// <summary>
    /// The chapter's speakable segments in source order. The interleaving matches the synthesis
    /// planner's ordered segments: dialogue spans in source order with speakable gaps between
    /// them as narrator segments. Quote-only spans stay unconsumed so the surrounding narration
    /// keeps its characters, and unspeakable gaps emit no segment at all.
    /// </summary>
    public static IReadOnlyList<VoiceFixSegment> BuildSegments(Chapter chapter, AnalysisResult analysis)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        ArgumentNullException.ThrowIfNull(analysis);

        var spans = new List<(SourceSpan Span, string? SpeakerId, bool IsSpeakableQuote)>();
        foreach (DialoguePassage passage in analysis.DialoguePassages())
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

        var segments = new List<VoiceFixSegment>();
        int cursor = 0;
        foreach ((SourceSpan span, string? speakerId, bool speakable) in spans)
        {
            int start = span.CharStart;
            int end = span.CharEnd;
            if (start < 0 || end > chapter.Text.Length || start > end || !speakable)
            {
                continue;
            }
            if (start > cursor && SynthesisChunkPlanner.IsSpeakable(chapter.Text[cursor..start]))
            {
                segments.Add(new VoiceFixSegment(cursor, start, null, true));
            }
            segments.Add(new VoiceFixSegment(start, end, speakerId, false));
            cursor = end;
        }
        if (cursor < chapter.Text.Length && SynthesisChunkPlanner.IsSpeakable(chapter.Text[cursor..]))
        {
            segments.Add(new VoiceFixSegment(cursor, chapter.Text.Length, null, true));
        }
        return segments;
    }

    /// <summary>
    /// Renders one user block: the context line, the read-only overlap passages numbered below
    /// zero, then the block's own passages numbered from zero. <paramref name="own"/> sizes the
    /// block; overlap lines are context and are never counted against the block's character size.
    /// </summary>
    public static VoiceFixUserBlock RenderUserBlock(
        string bookTitle,
        Chapter chapter,
        IReadOnlyList<VoiceFixSegment> own,
        IReadOnlyList<VoiceFixSegment>? overlap = null)
    {
        ArgumentNullException.ThrowIfNull(bookTitle);
        ArgumentNullException.ThrowIfNull(chapter);
        ArgumentNullException.ThrowIfNull(own);

        string contextLine = BuildContextLine(bookTitle, chapter);
        var lines = new StringBuilder(contextLine);
        var overlapPassages = new List<VoiceFixPassage>();
        if (overlap is not null)
        {
            for (int index = 0; index < overlap.Count; index++)
            {
                VoiceFixSegment segment = overlap[index];
                AddPassage(
                    lines,
                    overlapPassages,
                    index - overlap.Count,
                    segment.SpeakerId,
                    segment.IsNarrator,
                    Slice(chapter, segment),
                    null);
            }
        }

        var passages = new List<VoiceFixPassage>();
        foreach (VoiceFixSegment segment in own)
        {
            SourceSpan? span = segment.IsNarrator
                ? null
                : new SourceSpan(chapter.SpineIndex, chapter.SourceHref, segment.Start, segment.End);
            AddPassage(
                lines,
                passages,
                passages.Count,
                segment.SpeakerId,
                segment.IsNarrator,
                Slice(chapter, segment),
                span);
        }
        return new VoiceFixUserBlock(contextLine, lines.ToString(), passages, overlapPassages);
    }

    private static string Slice(Chapter chapter, VoiceFixSegment segment) =>
        chapter.Text[segment.Start..segment.End];

    private static void AddPassage(
        StringBuilder lines,
        List<VoiceFixPassage> passages,
        int index,
        string? speakerId,
        bool isNarrator,
        string slice,
        SourceSpan? span)
    {
        string text = Flatten(slice);
        var passage = new VoiceFixPassage(index, speakerId, isNarrator, span, text);
        passages.Add(passage);
        lines.Append('\n');
        lines.Append('[');
        lines.Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        lines.Append("] speaker=");
        lines.Append(passage.SpeakerLabel);
        lines.Append(' ');
        lines.Append(text);
    }

    private static string Flatten(string slice) =>
        string.Join(' ', slice.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
