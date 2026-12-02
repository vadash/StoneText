using System.Text.RegularExpressions;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis.Online;

/// <summary>One sentence line plus its source span; spans partition the input text.</summary>
public sealed record SplitSentence(string Text, SourceSpan Span);

/// <summary>
/// Splits book text into sentence lines that the LLM passes can consume, keeping each
/// sentence's source span. A long sentence splits on commas and a long paragraph force-splits
/// at its last safe boundary, so every line stays under the character caps.
/// </summary>
public static partial class SentenceSplitter
{
    public const int MaxSentenceChars = 300;
    public const int MaxParagraphChars = 2000;
    public const int MinChunkChars = 500;

    public static int EstimateTokens(string text) => (text.Length + 3) / 4;

    public static IReadOnlyList<SplitSentence> SplitIntoSentences(string text) =>
        SplitAtParagraphs(text, CalibreText.ParagraphStarts(text));

    private static List<SplitSentence> SplitAtParagraphs(string text, IReadOnlyList<int> paragraphStarts)
    {
        SortedSet<int> cuts = [];
        foreach (int value in paragraphStarts)
        {
            int cut = Math.Clamp(value, 0, text.Length);
            if (cut > 0 && cut < text.Length)
                cuts.Add(cut);
        }
        if (cuts.Count == 0)
            return SplitWithOffsets(text);
        List<SplitSentence> sentences = [];
        int start = 0;
        foreach (int cut in cuts)
        {
            AppendSegment(text, start, cut, sentences);
            start = cut;
        }
        AppendSegment(text, start, text.Length, sentences);
        return sentences;
    }

    private static void AppendSegment(string text, int start, int end, List<SplitSentence> sentences)
    {
        string segment = end > start ? text.Substring(start, end - start) : string.Empty;
        foreach (SplitSentence sentence in SplitWithOffsets(segment))
        {
            sentences.Add(sentence with
            {
                Span = sentence.Span with
                {
                    CharStart = sentence.Span.CharStart + start,
                    CharEnd = sentence.Span.CharEnd + start,
                },
            });
        }
    }

    private static List<SplitSentence> SplitWithOffsets(string text)
    {
        List<SplitSentence> sentences = [];
        int lineStart = 0;
        int lineIndex = 0;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length > 0)
            {
                int offset = rawLine.IndexOf(line, StringComparison.Ordinal);
                sentences.AddRange(SplitParagraph(lineIndex, lineStart + offset, line));
            }

            lineStart += rawLine.Length + 1;
            lineIndex++;
        }

        return ForceSplitLongParagraphs(sentences);
    }

    private static List<SplitSentence> SplitParagraph(int lineIndex, int contentStart, string line)
    {
        List<SplitSentence> sentences = [];
        int cursor = 0;
        while (cursor < line.Length)
        {
            while (cursor < line.Length && char.IsWhiteSpace(line[cursor]))
            {
                cursor++;
            }

            if (cursor >= line.Length)
            {
                break;
            }

            int end = FindSentenceEnd(line, cursor);
            string candidate = line.Substring(cursor, end - cursor).Trim();
            if (candidate.Length > 0 && IsPronounceable(candidate))
            {
                int head = line.IndexOf(candidate, cursor, StringComparison.Ordinal);
                sentences.Add(new SplitSentence(
                    candidate,
                    new SourceSpan(lineIndex, contentStart + head, contentStart + head + candidate.Length)));
            }

            cursor = end;
        }

        List<SplitSentence> result = [];
        foreach (SplitSentence sentence in sentences)
        {
            if (sentence.Text.Length <= MaxSentenceChars)
            {
                result.Add(sentence);
            }
            else
            {
                result.AddRange(SplitLongSentence(sentence));
            }
        }

        return result;
    }

    private static int FindSentenceEnd(string line, int start)
    {
        int quoteDepth = 0;
        bool straightOpen = false;
        int i = start;
        while (i < line.Length)
        {
            char c = line[i];
            if (c is '"' or '“' or '”' or '«' or '»' or '„' or '‘' or '‹' or '›')
            {
                // A straight mark toggles only when it opens or closes; inch marks
                // and stray closers leave the depth untouched, like keying.
                if (c == '‘' && QuoteTypography.IsYearElision(line, i))
                {
                    i++;
                    continue;
                }

                if (c == '"' && !QuoteTypography.TrackStraight(line, i, ref straightOpen))
                {
                    // A straight mark that neither opens nor closes straight quotes still
                    // ends a typographic quote it cannot open inside (“...world"): the
                    // shapes mix in converted text, and the sentence ends after the mark.
                    if (quoteDepth != 0 && !QuoteTypography.IsInchMark(line, i))
                    {
                        quoteDepth = 0;
                    }

                    i++;
                    continue;
                }

                quoteDepth = quoteDepth == 0 ? 1 : 0;
                i++;
                continue;
            }

            if (c is '.' or '!' or '?' or '…')
            {
                if (quoteDepth == 0 && TrySkipGuillemetSpan(line, i, out int spanEnd))
                {
                    i = spanEnd;
                    continue;
                }

                int runEnd = i + 1;
                while (runEnd < line.Length && (line[runEnd] is '.' or '!' or '?' or '…'))
                {
                    runEnd++;
                }

                int look = runEnd;
                while (true)
                {
                    int gap = look;
                    while (gap < line.Length && char.IsWhiteSpace(line[gap]))
                    {
                        gap++;
                    }

                    if (gap < line.Length && line[gap] is '.' or '!' or '?' or '…')
                    {
                        look = gap + 1;
                        while (look < line.Length && (line[look] is '.' or '!' or '?' or '…'))
                        {
                            look++;
                        }
                    }
                    else
                    {
                        break;
                    }
                }

                runEnd = look;

                int closeEnd = runEnd;
                while (closeEnd < line.Length && line[closeEnd] is '"' or '\'' or ')' or ']' or '}' or '»' or '”' or '’')
                {
                    closeEnd++;
                }

                int next = closeEnd;
                while (next < line.Length && char.IsWhiteSpace(line[next]))
                {
                    next++;
                }

                bool strongBreak = c is '!' or '?';
                bool singleDot = c is '.' && runEnd - i == 1;
                bool atLineEnd = next >= line.Length;
                bool nextIsOpener = next < line.Length && line[next] is '"' or '“' or '«' or '„' or '‘' or '‹';
                bool nextIsUpper = next < line.Length && IsSentenceStarter(line[next]);
                // A period inside American-style ." sits at quoteDepth 1 even though the
                // closing quote follows immediately, so judge the depth after consuming
                // the closers in [runEnd, closeEnd), not the pre-close depth.
                int effectiveDepth = ClosingDepth(line, quoteDepth, runEnd, closeEnd);
                bool closedQuote = quoteDepth != 0 && effectiveDepth == 0;
                // No sentence starts with a lowercase letter in English or Russian, so a
                // closed quote followed by lowercase ("Wait!" he yelled, "Why?" she
                // informed him) never splits, for every verb with zero list growth.
                bool nextIsLowerLetter = next < line.Length && char.IsLower(line[next]);
                // An attached dialogue tag is never a boundary, even on ? or !: the old
                // single-word check split "Hello!" she shouted while keeping "Hello."
                // Grant says only by accident of the stale depth.
                bool speechTag = !atLineEnd && IsSpeechTagFollowing(line, next);
                bool abbreviationDot = singleDot && !atLineEnd && !nextIsOpener && !nextIsUpper && IsAbbreviationDot(line, i);
                if (atLineEnd)
                {
                    if (!abbreviationDot)
                    {
                        return closeEnd;
                    }
                }
                else if (speechTag)
                {
                    // Attached dialogue tag: keep scanning, never split here.
                }
                else if (!abbreviationDot)
                {
                    if (closedQuote)
                    {
                        // A closed quote followed by a new clause ends the sentence, but
                        // never on a lowercase continuation ("and he left" included).
                        if (!nextIsLowerLetter && (strongBreak || nextIsOpener || nextIsUpper))
                        {
                            return closeEnd;
                        }
                    }
                    else if (effectiveDepth == 0)
                    {
                        if (strongBreak || nextIsOpener || nextIsUpper)
                        {
                            return closeEnd;
                        }
                    }
                    // Inside a multi-sentence quote with no closing quote yet: no split.
                }

                i = runEnd;
                continue;
            }

            i++;
        }

        return line.Length;
    }

    private static bool TrySkipGuillemetSpan(string line, int punct, out int spanEnd)
    {
        spanEnd = punct + 1;
        int open = line.LastIndexOf('«', punct);
        int close = line.IndexOf('»', punct);
        if (open < 0 || close < 0 || close < punct)
        {
            return false;
        }

        int closeEnd = close + 1;
        while (closeEnd < line.Length && char.IsWhiteSpace(line[closeEnd]))
        {
            closeEnd++;
        }

        bool atEnd = closeEnd >= line.Length;
        bool nextIsDash = !atEnd && line[closeEnd] is '—' or '-' or '–';
        if (!atEnd && !nextIsDash)
        {
            return false;
        }

        spanEnd = close + 1;
        return true;
    }

    private static bool IsSentenceStarter(char c) =>
        char.IsUpper(c) || (c >= 'А' && c <= 'я') || c is 'Ё' or 'ё';
    /// <summary>
    /// The quote depth after consuming any closing quotes in [runEnd, closeEnd).
    /// Multi-sentence quotes ("First sentence. Second sentence.") consume no closing
    /// quote there, so the depth is unchanged and no boundary is reported.
    /// </summary>
    private static int ClosingDepth(string line, int quoteDepth, int runEnd, int closeEnd)
    {
        int depth = quoteDepth;
        for (int k = runEnd; k < closeEnd; k++)
        {
            if (line[k] is '"' or '“' or '”' or '«' or '»' or '„' or '‘' or '‹' or '›')
            {
                depth = depth == 0 ? 1 : 0;
            }
        }
        return depth;
    }

    /// <summary>
    /// Whether the text at <paramref name="next"/> continues the dialogue sentence as an
    /// attached speech tag: pronoun, proper name, or determiner phrase plus a finite speech
    /// verb (Mara asked, he says, Grant says, said Alice, the man says, a voice asked),
    /// optionally led by an em-dash (— сказал он). Action beats (Grant points, He leaves,
    /// The man scratches) carry no speech verb and return false.
    /// </summary>
    private static bool IsSpeechTagFollowing(string line, int next)
    {
        int i = next;
        if (i < line.Length && line[i] is '—' or '-' or '–')
        {
            i++;
        }
        string first = ReadWord(line, ref i);
        if (first.Length == 0)
        {
            return false;
        }
        int afterFirst = i;
        string second = ReadWord(line, ref i);
        string lowerFirst = first.ToLowerInvariant();
        string lowerSecond = second.ToLowerInvariant();
        if (IsSpeechVerb(lowerFirst) && (IsPronoun(lowerSecond) || IsProperName(second)))
        {
            return true;
        }
        if (IsPronoun(lowerFirst) && IsSpeechVerb(lowerSecond))
        {
            return true;
        }
        if (IsProperName(first) && IsSpeechVerb(lowerSecond))
        {
            return true;
        }
        if (!IsDeterminer(lowerFirst))
        {
            return false;
        }
        int clause = afterFirst;
        return ClauseContainsSpeechVerb(line, ref clause);
    }

    /// <summary>
    /// Whether the current clause (up to 8 words, stopping at punctuation) contains a
    /// finite speech verb. Lets determiner tags carry modifiers ("a guard near the hatch
    /// barked", "the man with the gun shouted") while action beats ("the man scratches
    /// his thick paunch") still return false.
    /// </summary>
    private static bool ClauseContainsSpeechVerb(string line, ref int i)
    {
        for (int words = 0; words < 8; words++)
        {
            string word = ReadWord(line, ref i);
            if (word.Length == 0)
            {
                return false;
            }
            if (IsSpeechVerb(word.ToLowerInvariant()))
            {
                return true;
            }
        }
        return false;
    }

    private static string ReadWord(string line, ref int i)
    {
        while (i < line.Length && char.IsWhiteSpace(line[i]))
        {
            i++;
        }
        int start = i;
        while (i < line.Length && char.IsLetter(line[i]))
        {
            i++;
        }
        return line.Substring(start, i - start);
    }

    private static bool IsPronoun(string word) => word is "he" or "she" or "they" or "i" or "он" or "она" or "они" or "я";

    private static bool IsDeterminer(string word) => word is "the" or "a" or "an";

    private static bool IsProperName(string word) => word.Length > 0 && char.IsUpper(word[0]);

    private static bool IsSpeechVerb(string word) => word is
        "said" or "says" or "asked" or "asks" or "replied" or "replies" or
        "answered" or "answers" or "whispered" or "whispers" or "shouted" or "shouts" or
        "muttered" or "mutters" or "called" or "calls" or "barked" or "barks" or
        "snapped" or "snaps" or "added" or "adds" or
        "сказал" or "сказала" or "спросил" or "спросила" or "ответил" or "ответила";

    private static bool IsAbbreviationDot(string line, int dot)
    {
        bool letterBefore = dot > 0 && char.IsLetter(line[dot - 1]);
        bool letterAfter = dot + 1 < line.Length && char.IsLetter(line[dot + 1]);
        if (letterBefore && letterAfter)
        {
            return true;
        }

        int wordStart = dot - 1;
        while (wordStart >= 0 && char.IsLetter(line[wordStart]))
        {
            wordStart--;
        }

        string before = line.Substring(wordStart + 1, dot - wordStart - 1);
        if (before.Length > 0 && before.Length <= 4 && before.All(char.IsLetter) && char.IsUpper(before[0]))
        {
            return true;
        }

        return false;
    }

    private static List<SplitSentence> SplitLongSentence(SplitSentence sentence)
    {
        if (SeparatorRun().IsMatch(sentence.Text))
        {
            string[] parts = SeparatorRun().Split(sentence.Text);
            List<SplitSentence> split = SliceBySpans(sentence, parts);
            if (split.Count > 1)
            {
                List<SplitSentence> result = [];
                foreach (SplitSentence part in split)
                {
                    if (part.Text.Length <= MaxSentenceChars)
                    {
                        result.Add(part);
                    }
                    else
                    {
                        result.AddRange(SplitOnCommas(part, MaxSentenceChars));
                    }
                }

                return result;
            }
        }

        List<SplitSentence> commaSplit = SplitOnCommas(sentence, MaxSentenceChars);
        if (commaSplit.Count > 1)
        {
            return commaSplit;
        }

        return [sentence];
    }

    private static List<SplitSentence> SliceBySpans(SplitSentence sentence, string[] parts)
    {
        List<SplitSentence> result = [];
        int cursor = 0;
        foreach (string part in parts)
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0 || !IsPronounceable(trimmed))
            {
                cursor += part.Length;
                continue;
            }

            int relative = sentence.Text.IndexOf(trimmed, cursor, StringComparison.Ordinal);
            if (relative < 0)
            {
                cursor += part.Length;
                continue;
            }

            result.Add(new SplitSentence(
                trimmed,
                sentence.Span with { CharStart = sentence.Span.CharStart + relative, CharEnd = sentence.Span.CharStart + relative + trimmed.Length }));
            cursor = relative + trimmed.Length;
        }

        return result;
    }

    private static List<SplitSentence> SplitOnCommas(SplitSentence sentence, int maxChars)
    {
        List<SplitSentence> result = [];
        string current = string.Empty;
        int currentStart = 0;
        string[] segments = sentence.Text.Split(',');
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            string candidate = current.Length > 0 ? current + "," + segment : segment;
            if (candidate.Length > maxChars && current.Length > 0)
            {
                string trimmed = current.Trim();
                if (trimmed.Length > 0 && IsPronounceable(trimmed))
                {
                    int relative = sentence.Text.IndexOf(trimmed, currentStart, StringComparison.Ordinal);
                    int start = sentence.Span.CharStart + relative;
                    result.Add(new SplitSentence(trimmed, sentence.Span with { CharStart = start, CharEnd = start + trimmed.Length }));
                    currentStart = relative + trimmed.Length + 1;
                }

                current = segment;
            }
            else
            {
                current = candidate;
            }
        }

        string tail = current.Trim();
        if (tail.Length > 0 && IsPronounceable(tail))
        {
            int relative = sentence.Text.LastIndexOf(tail, StringComparison.Ordinal);
            int start = sentence.Span.CharStart + (relative >= 0 ? relative : sentence.Text.Length - tail.Length);
            result.Add(new SplitSentence(tail, sentence.Span with { CharStart = start, CharEnd = start + tail.Length }));
        }

        return result;
    }

    private static List<SplitSentence> ForceSplitLongParagraphs(List<SplitSentence> sentences)
    {
        List<SplitSentence> result = [];
        foreach (SplitSentence sentence in sentences)
        {
            if (sentence.Text.Length <= MaxParagraphChars)
            {
                result.Add(sentence);
                continue;
            }

            string remaining = sentence.Text;
            while (remaining.Length > MaxParagraphChars)
            {
                int lastSpace = remaining.LastIndexOf(' ', MaxParagraphChars);
                int lastComma = remaining.LastIndexOf(',', MaxParagraphChars);
                int splitPoint = MaxParagraphChars;
                if (lastComma > MinChunkChars && lastComma > lastSpace)
                {
                    splitPoint = lastComma + 1;
                }
                else if (lastSpace > MinChunkChars)
                {
                    splitPoint = lastSpace + 1;
                }

                string head = remaining.Substring(0, splitPoint).Trim();
                int headStart = sentence.Span.CharEnd - remaining.Length;
                result.Add(new SplitSentence(head, sentence.Span with { CharStart = headStart, CharEnd = headStart + head.Length }));
                remaining = remaining.Substring(splitPoint).Trim();
            }

            if (remaining.Length > 0)
            {
                result.Add(new SplitSentence(
                    remaining,
                    sentence.Span with { CharStart = sentence.Span.CharEnd - remaining.Length, CharEnd = sentence.Span.CharEnd }));
            }
        }

        return result;
    }

    private static bool IsPronounceable(string text)
    {
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex("""[¯_]{5,}""")]
    private static partial Regex SeparatorRun();
}
