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
/// One speakable unit of a chapter in source order: a dialogue turn or the narration between
/// turns. A turn fuses a dialogue span with the adjacent narration that claims its speaker
/// (a speech tag, a pronoun tag, or an action beat naming the same speaker); it cuts at the
/// first competing claim or turn change. Unspeakable gaps and quote-only spans emit no unit,
/// matching the synthesis planner's ordered segments.
/// </summary>
internal sealed record VoiceFixSegment(
    int Start,
    int End,
    string? SpeakerId,
    bool IsNarrator,
    SourceSpan? Anchor = null)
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
    /// The chapter's speakable turns in source order. Dialogue spans in source order fuse with
    /// the adjacent narration that claims the same speaker, so one speech turn is one passage;
    /// pure scenery and turn changes stay narrator gaps. Quote-only spans stay unconsumed so the
    /// surrounding narration keeps its characters, and unspeakable gaps emit no segment at all.
    /// Corrections bind to the turn's anchor: its longest dialogue span.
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
        return FuseTurns(chapter, analysis, segments);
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
                : segment.Anchor
                    ?? new SourceSpan(chapter.SpineIndex, chapter.SourceHref, segment.Start, segment.End);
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
    /// <summary>
    /// Groups the ordered segments into single-speaker turns. A turn extends over an adjacent
    /// narrator gap while the gap claims exactly the speaker of the run: a name from the roster
    /// (display name or alias) beside a speech or action verb, or a bare pronoun tag. It cuts at
    /// the first competing roster name, at a second pronoun run, or at scenery with no claim.
    /// The turn's anchor is its longest dialogue span, so corrections bind to one source span.
    private static List<VoiceFixSegment> FuseTurns(
        Chapter chapter,
        AnalysisResult analysis,
        List<VoiceFixSegment> segments)
    {
        var byId = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (CharacterReview row in analysis.Characters)
        {
            var surfaces = new List<string>();
            if (!string.IsNullOrWhiteSpace(row.DisplayName))
            {
                surfaces.Add(row.DisplayName);
            }
            foreach (string alias in row.Aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    surfaces.Add(alias);
                }
            }
            byId[row.CharacterId] = surfaces;
        }
        var allNames = byId.Values.SelectMany(surfaces => surfaces).ToList();

        var turns = new List<VoiceFixSegment>();
        VoiceFixSegment? pending = null;
        int index = 0;
        while (index < segments.Count)
        {
            VoiceFixSegment segment = segments[index];
            if (segment.IsNarrator)
            {
                // A gap after a turn extends it when it claims the turn's speaker; otherwise
                // it waits as a lead-in for the next dialogue span.
                if (turns.Count > 0 && turns[^1].IsDialogue
                    && ClaimsOnly(
                        chapter.Text[segment.Start..segment.End],
                        turns[^1].SpeakerId, byId, allNames))
                {
                    VoiceFixSegment previous = turns[^1];
                    SourceSpan keep = previous.Anchor
                        ?? new SourceSpan(chapter.SpineIndex, chapter.SourceHref, previous.Start, previous.End);
                    turns[^1] = new VoiceFixSegment(
                        previous.Start, segment.End, previous.SpeakerId, false, keep);
                    pending = null;
                }
                else
                {
                    pending = segment;
                }
                index++;
                continue;
            }
            int start = segment.Start;
            int end = segment.End;
            string? speaker = segment.SpeakerId;
            SourceSpan anchor = new(chapter.SpineIndex, chapter.SourceHref, segment.Start, segment.End);
            if (pending is not null
                && ClaimsOnly(chapter.Text[pending.Start..pending.End], speaker, byId, allNames))
            {
                start = pending.Start;
            }
            else if (pending is not null)
            {
                turns.Add(pending);
            }
            pending = null;
            // Absorb trailing narration that claims only this run's speaker, then keep fusing
            // across same-speaker dialogue spans while the gap between claims only this run.
            int next = index + 1;
            while (next < segments.Count && segments[next].IsNarrator
                && ClaimsOnly(chapter.Text[segments[next].Start..segments[next].End], speaker, byId, allNames))
            {
                end = segments[next].End;
                next++;
            }
            while (next < segments.Count && !segments[next].IsNarrator
                && string.Equals(segments[next].SpeakerId, speaker, StringComparison.Ordinal)
                && ClaimsOnly(chapter.Text[end..segments[next].Start], speaker, byId, allNames))
            {
                end = segments[next].End;
                if (segments[next].End - segments[next].Start > anchor.CharEnd - anchor.CharStart)
                {
                    anchor = new(chapter.SpineIndex, chapter.SourceHref, segments[next].Start, segments[next].End);
                }
                next++;
                while (next < segments.Count && segments[next].IsNarrator
                    && ClaimsOnly(chapter.Text[segments[next].Start..segments[next].End], speaker, byId, allNames))
                {
                    end = segments[next].End;
                    next++;
                }
            }
            turns.Add(new VoiceFixSegment(start, end, speaker, false, anchor));
            index = next > index ? next : index + 1;
        }
        if (pending is not null)
        {
            turns.Add(pending);
        }
        return turns;
    }

    private static readonly string[] SpeechVerbs =
    [
        "said", "says", "asked", "replied", "answered", "muttered", "whispered", "shouted",
        "called", "exclaimed", "added", "continued", "noted", "explained", "inquired",
        "complained", "suggested", "guessed", "countered", "ordered", "demanded", "greeted",
        "responded", "observed", "insisted", "announced", "repeated",
    ];

    private static readonly string[] ActionVerbs =
    [
        "smiled", "frowned", "looked", "glanced", "stared", "blinked", "nodded", "laughed",
        "chuckled", "sighed", "blushed", "shrugged", "winked", "coughed", "gestured", "studied",
    ];

    private static readonly string[] Pronouns = ["he", "she", "they", "him", "her", "them"];

    /// <summary>
    /// Whether the narration claims only the given speaker: it names no other roster surface,
    /// and either names the speaker beside a speech/action verb or carries a bare pronoun tag.
    private static bool ClaimsOnly(
        string narration,
        string? speaker,
        Dictionary<string, List<string>> byId,
        List<string> allNames)
    {
        if (string.IsNullOrWhiteSpace(narration))
        {
            return true;
        }
        string unquoted = System.Text.RegularExpressions.Regex.Replace(narration, "\"[^\"]*\"", " ");
        string[] words = unquoted.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        List<string> mine = speaker is not null && byId.TryGetValue(speaker, out List<string>? surfaces)
            ? surfaces
            : [];
        bool namesSpeaker = false;
        foreach (string word in words)
        {
            string bare = word.Trim(',', ':', ';', '"', '\'', '“', '”', '‘', '’', '.', '!', '?');
            foreach (string name in allNames)
            {
                if (string.Equals(bare, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (mine.Any(surface => string.Equals(bare, surface, StringComparison.OrdinalIgnoreCase)))
                    {
                        namesSpeaker = true;
                    }
                    else
                    {
                        return false;
                    }
                }
            }
        }
        foreach (string word in words)
        {
            string bare = word.Trim(',', ':', ';', '"', '\'', '“', '”', '‘', '’', '.', '!', '?').ToLowerInvariant();
            if (Array.IndexOf(Pronouns, bare) >= 0)
            {
                return HasVerb(words);
            }
        }
        return namesSpeaker && HasVerb(words);
    }

    private static bool HasVerb(string[] words)
    {
        foreach (string word in words)
        {
            string bare = word.Trim(',', ':', ';', '"', '\'', '“', '”', '‘', '’', '.', '!', '?');
            if (Array.IndexOf(SpeechVerbs, bare.ToLowerInvariant()) >= 0
                || Array.IndexOf(ActionVerbs, bare.ToLowerInvariant()) >= 0)
            {
                return true;
            }
        }
        return false;
    }
}
