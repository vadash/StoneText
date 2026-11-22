using System.Text.RegularExpressions;
using StoneText.App.Analysis;

namespace StoneText.App.Analysis.Online;

/// <summary>One sentence line plus its source span; spans partition the input text.</summary>
public sealed record SplitSentence(string Text, SourceSpan Span)
{
    /// <summary>
    /// False when the source paragraph holds no quoted dialogue. The assign pass must not key
    /// such a sentence, so it stays unattributable and falls back to the narrator.
    /// </summary>
    public bool Assignable { get; init; } = true;
}

/// <summary>One token-budgeted block of sentence lines plus the first line index.</summary>
public sealed record SplitBlock(int BlockIndex, IReadOnlyList<SplitSentence> Sentences, int SentenceStartIndex);

/// <summary>
/// The edgetts text splitter as a pure offline builder: lines split into sentences small
/// enough for the LLM passes, then packed into token-budgeted blocks that prefer semantic
/// scene breaks near the block end. Every sentence line carries its source span.
/// </summary>
public static partial class SentenceSplitter
{
    // One packing budget for both passes: the target guides semantic breaks, the hard cap
    // is never exceeded so a block plus overlap and prompt overhead still fits the entry input cap.
    public const int BlockTargetTokens = 4000;
    public const int BlockHardCapTokens = 8000;
    public const int OverlapSentenceCount = 10;
    public const int MaxSentenceChars = 300;
    public const int MaxParagraphChars = 2000;
    public const int MinChunkChars = 500;
    public const double SemanticBreakWarningRatio = 0.85;

    public static int EstimateTokens(string text) => (text.Length + 3) / 4;

    public static IReadOnlyList<SplitSentence> SplitIntoSentences(string text) =>
        SplitWithOffsets(text);

    // Breaks land in the whitespace gap where the next paragraph starts, so each segment
    // restarts quote-depth tracking and a trailing quote cannot fuse with next narration.
    public static IReadOnlyList<SplitSentence> SplitIntoSentences(string text, IReadOnlyList<int>? paragraphBreaks)
    {
        if (paragraphBreaks is null || paragraphBreaks.Count == 0)
            return SplitWithOffsets(text);
        SortedSet<int> cuts = [];
        foreach (int value in paragraphBreaks)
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

    public static IReadOnlyList<SplitBlock> SplitIntoBlocks(IReadOnlyList<SplitSentence> sentences, int maxTokens) =>
        PackBlocks(sentences switch
        {
            List<SplitSentence> list => list,
            _ => sentences.ToList(),
        }, maxTokens, maxTokens);

    public static IReadOnlyList<SplitBlock> SplitIntoBlocks(
        IReadOnlyList<SplitSentence> sentences, int targetTokens, int hardCapTokens) =>
        PackBlocks(sentences switch
        {
            List<SplitSentence> list => list,
            _ => sentences.ToList(),
        }, targetTokens, hardCapTokens);

    public static IReadOnlyList<SplitBlock> SplitExtractBlocks(string text) =>
        PackBlocks(SplitWithOffsets(text), BlockTargetTokens, BlockHardCapTokens);

    public static IReadOnlyList<SplitBlock> SplitAssignBlocks(string text) =>
        PackBlocks(SplitWithOffsets(text), BlockTargetTokens, BlockHardCapTokens);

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
                sentences.AddRange(SplitParagraph(lineIndex, lineStart + offset, line, HasQuotedDialogue(line)));
            }

            lineStart += rawLine.Length + 1;
            lineIndex++;
        }

        return ForceSplitLongParagraphs(sentences);
    }

    private static List<SplitSentence> SplitParagraph(int lineIndex, int contentStart, string line, bool hasQuotedDialogue)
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
                    new SourceSpan(lineIndex, string.Empty, contentStart + head, contentStart + head + candidate.Length))
                {
                    Assignable = hasQuotedDialogue,
                });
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
        int i = start;
        while (i < line.Length)
        {
            char c = line[i];
            if (c is '"' or '“' or '”' or '«' or '»' or '„' or '‘' or '‹' or '›')
            {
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
                bool inlineSpeechTag = !atLineEnd && !nextIsOpener && !nextIsUpper && IsInlineSpeechTag(line, next);
                bool abbreviationDot = singleDot && !atLineEnd && !nextIsOpener && !nextIsUpper && IsAbbreviationDot(line, i);
                if (quoteDepth == 0 || atLineEnd || inlineSpeechTag)
                {
                    if (strongBreak || atLineEnd || nextIsOpener || nextIsUpper)
                    {
                        if (!abbreviationDot)
                        {
                            return closeEnd;
                        }
                    }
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
    private static bool IsInlineSpeechTag(string line, int next)
    {
        int wordEnd = next;
        while (wordEnd < line.Length && (char.IsLetter(line[wordEnd]) || line[wordEnd] is 'ё' or 'Ё'))
        {
            wordEnd++;
        }

        string word = line.Substring(next, wordEnd - next).ToLowerInvariant();
        return word is "he" or "she" or "they" or "said" or "asked" or "shouted" or "whispered" or "replied" or "он" or "она" or "они" or "сказал" or "сказала";
    }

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
                sentence.Span with { CharStart = sentence.Span.CharStart + relative, CharEnd = sentence.Span.CharStart + relative + trimmed.Length })
            {
                Assignable = sentence.Assignable,
            });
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
                    result.Add(new SplitSentence(trimmed, sentence.Span with { CharStart = start, CharEnd = start + trimmed.Length })
                    {
                        Assignable = sentence.Assignable,
                    });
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
            result.Add(new SplitSentence(tail, sentence.Span with { CharStart = start, CharEnd = start + tail.Length })
            {
                Assignable = sentence.Assignable,
            });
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
                result.Add(new SplitSentence(head, sentence.Span with { CharStart = headStart, CharEnd = headStart + head.Length })
                {
                    Assignable = sentence.Assignable,
                });
                remaining = remaining.Substring(splitPoint).Trim();
            }

            if (remaining.Length > 0)
            {
                result.Add(new SplitSentence(
                    remaining,
                    sentence.Span with { CharStart = sentence.Span.CharEnd - remaining.Length, CharEnd = sentence.Span.CharEnd })
                {
                    Assignable = sentence.Assignable,
                });
            }
        }

        return result;
    }

    private static List<SplitBlock> PackBlocks(List<SplitSentence> sentences, int targetTokens, int hardCapTokens)
    {
        List<SplitBlock> blocks = [];
        List<SplitSentence> current = [];
        int currentTokens = 0;
        int sentenceStartIndex = 0;
        int blockIndex = 0;
        double warningThreshold = targetTokens * SemanticBreakWarningRatio;

        for (int i = 0; i < sentences.Count; i++)
        {
            SplitSentence sentence = sentences[i];
            int tokens = EstimateTokens(sentence.Text);
            if (currentTokens > warningThreshold)
            {
                int priority = GetBreakPriority(sentence.Text);
                if (priority == 1)
                {
                    if (current.Count > 0)
                    {
                        blocks.Add(new SplitBlock(blockIndex++, current.ToArray(), sentenceStartIndex));
                    }

                    current = [];
                    currentTokens = 0;
                    while (i + 1 < sentences.Count && GetBreakPriority(sentences[i + 1].Text) == 1)
                    {
                        i++;
                    }

                    sentenceStartIndex = i + 1;
                    continue;
                }

                if (priority == 2)
                {
                    if (current.Count > 0)
                    {
                        blocks.Add(new SplitBlock(blockIndex++, current.ToArray(), sentenceStartIndex));
                    }

                    current = [];
                    currentTokens = 0;
                    sentenceStartIndex = i;
                }

                if (priority == 3)
                {
                    current.Add(sentence);
                    currentTokens += tokens;
                    blocks.Add(new SplitBlock(blockIndex++, current.ToArray(), sentenceStartIndex));
                    current = [];
                    currentTokens = 0;
                    sentenceStartIndex = i + 1;
                    continue;
                }
            }

            if (currentTokens + tokens > hardCapTokens && current.Count > 0)
            {
                blocks.Add(new SplitBlock(blockIndex++, current.ToArray(), sentenceStartIndex));
                current = [];
                currentTokens = 0;
                sentenceStartIndex = i;
            }

            current.Add(sentence);
            currentTokens += tokens;
        }

        if (current.Count > 0)
        {
            blocks.Add(new SplitBlock(blockIndex++, current.ToArray(), sentenceStartIndex));
        }

        return blocks;
    }

    private static int GetBreakPriority(string sentence)
    {
        string trimmed = sentence.Trim();
        if (trimmed.Length == 0)
        {
            return 0;
        }

        if (DividerOnly().IsMatch(trimmed) || trimmed is "* * *" or "<--->")
        {
            return 1;
        }

        if (trimmed.Length < 50 && ChapterHeader().IsMatch(trimmed))
        {
            return 2;
        }

        if (trimmed.Length > 150 && !HasDialogueSymbols(trimmed))
        {
            return 3;
        }

        return 0;
    }

    private static bool HasDialogueSymbols(string text) =>
        text.Contains('"')
        || text.Contains('«')
        || text.Contains('»')
        || text.Contains('—')
        || text.Contains('“')
        || text.Contains('”')
        || text.Contains('„')
        || text.Contains('‹')
        || text.Contains('›')
        || text.Contains('‘');

    // The same markers FindSentenceEnd tracks for quote depth. The typographic apostrophe
    // (U+2019) is excluded because English contractions must not mark a paragraph as dialogue.
    private static bool HasQuotedDialogue(string line) =>
        line.IndexOfAny(['"', '“', '”', '«', '»', '„', '‘', '‹', '›']) >= 0;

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

    [GeneratedRegex("""^[\-*_~=]{3,}$""")]
    private static partial Regex DividerOnly();

    [GeneratedRegex("""^(Chapter|Глава|Book|Prologue|Epilogue|Пролог|Эпилог)\s*\d*\s*$""", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeader();
}
