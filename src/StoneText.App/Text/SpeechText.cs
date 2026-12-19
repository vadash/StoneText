using System.Text;
using System.Text.RegularExpressions;
using StoneText.App.Persistence;

namespace StoneText.App.Text;

/// <summary>
/// The speech form of a planned chunk: invisible artifacts are removed, typographic runs are
/// normalized, enclosing delimiters are stripped symmetrically, the deterministic English
/// normalizer and the active pronunciation lexicon run, interior line breaks are joined because
/// OmniVoice deletes newlines with no separator, and only dangling trailing commas, colons,
/// dashes, and ellipses are trimmed. Terminal periods, question marks, and exclamation marks stay
/// because providers use them for cadence, and the quantity signs <c>%</c> and <c>‰</c> stay
/// because their spoken word is part of the number's meaning. Only the text a provider synthesizes
/// is shaped; the frozen chunk keeps its exact source text and hash.
/// </summary>
internal static partial class SpeechText
{
    /// <summary>The chunk text a provider receives: cleaned, normalized, lexicon-applied, with
    /// interior line breaks joined by a pause-appropriate separator.</summary>
    public static string ForProvider(
        string text, string? providerId = null, PronunciationLexicon? lexicon = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        string cleaned = RemoveInvisible(text);
        cleaned = NormalizeTypography(cleaned);
        cleaned = JoinLineBreaks(cleaned);
        cleaned = TrimEdgesAndEnclosingPairs(cleaned);
        cleaned = SpeechNormalizer.Normalize(cleaned);
        cleaned = (lexicon ?? PronunciationLexicon.Empty).Apply(cleaned, providerId);
        return cleaned.Trim();
    }

    private static string RemoveInvisible(string text) =>
        text.Contains('\u00AD') || text.Contains('\u200B') || text.Contains('\uFEFF')
            ? text.Replace("\u00AD", "", StringComparison.Ordinal)
                .Replace("\u200B", "", StringComparison.Ordinal)
                .Replace("\uFEFF", "", StringComparison.Ordinal)
            : text;

    private static string NormalizeTypography(string text)
    {
        string result = DashRun().Replace(text, ", ");
        result = DotRun().Replace(result, "\u2026");
        return result.Replace('\u201C', '"')
            .Replace('\u201D', '"')
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'');
    }

    private static string JoinLineBreaks(string text)
    {
        if (!text.Contains('\n') && !text.Contains('\r'))
            return text;
        return LineBreak().Replace(text, match => JoinLineBreak(text, match));
    }

    private static string JoinLineBreak(string text, Match match)
    {
        int before = match.Index - 1;
        while (before >= 0 && char.IsWhiteSpace(text[before]))
            before--;
        while (before >= 0 && IsClosingDelimiter(text[before]))
            before--;
        if (before < 0)
            return "";

        int after = match.Index + match.Length;
        while (after < text.Length && char.IsWhiteSpace(text[after]))
            after++;
        if (after >= text.Length)
            return "";

        return IsPauseTerminal(text[before]) ? " " : ". ";
    }

    private static bool IsPauseTerminal(char value) =>
        value is '.' or '!' or '?' or '\u2026' or ':' or ';' or ',' or '\u2014' or '\u2013';

    private static bool IsClosingDelimiter(char value) =>
        value is '"' or '\'' or ')' or ']' or '}' or '\u201D' or '\u2019' or '\u00BB' or '\u203A';

    private static string TrimEdgesAndEnclosingPairs(string text)
    {
        string current = text;
        while (true)
        {
            string before = current;
            current = TrimDangling(current);
            current = StripEnclosingPair(current);
            current = RemoveUnmatchedEdges(current);
            if (string.Equals(current, before, StringComparison.Ordinal))
                return current;
        }
    }

    private static string TrimDangling(string text)
    {
        int start = 0;
        int end = text.Length;
        while (start < end && char.IsWhiteSpace(text[start]))
            start++;
        while (end > start)
        {
            char last = text[end - 1];
            if (!char.IsWhiteSpace(last) && !IsDangling(last))
                break;
            end--;
        }
        return start == 0 && end == text.Length ? text : text[start..end];
    }

    private static bool IsDangling(char value) =>
        value is ',' or ';' or ':' or '\u2014' or '\u2013' or '\u2026' or '-';

    private static string RemoveUnmatchedEdges(string text)
    {
        int start = 0;
        int end = text.Length;
        while (end > start && IsUnmatchedCloser(text[start..end], text[end - 1]))
            end--;
        while (start < end && IsUnmatchedOpener(text[start..end], text[start]))
            start++;
        return start == 0 && end == text.Length ? text : text[start..end];
    }

    private static readonly (char Open, char Close)[] DelimiterPairs =
    [
        ('"', '"'),
        ('\'', '\''),
        ('*', '*'),
        ('(', ')'),
        ('[', ']'),
        ('{', '}'),
        ('\u201C', '\u201D'),
        ('\u2018', '\u2019'),
    ];

    private static bool IsUnmatchedCloser(string text, char closer)
    {
        if (MatchingOpener(closer) is not { } opener)
            return false;
        (int opens, int closes) = CountDelimiters(text, opener, closer);
        return closes > opens || (opener == closer && closes % 2 == 1);
    }

    private static bool IsUnmatchedOpener(string text, char opener)
    {
        if (MatchingCloser(opener) is not { } closer)
            return false;
        (int opens, int closes) = CountDelimiters(text, opener, closer);
        return opens > closes || (opener == closer && opens % 2 == 1);
    }

    private static string StripEnclosingPair(string text)
    {
        if (text.Length < 2)
            return text;
        char first = text[0];
        char last = text[^1];
        if (MatchingCloser(first) is not { } closer || last != closer)
            return text;
        if (first == last)
        {
            if (first == '\'')
            {
                bool enclosing = CountDelimiters(text, '\'', '\'').Opens % 2 == 0
                    ? IsEnclosingSamePair(text, '\'')
                    : true;
                return enclosing ? text[1..^1] : text;
            }
            return IsEnclosingSamePair(text, first) ? text[1..^1] : text;
        }
        return IsEnclosingDistinctPair(text, first, closer) ? text[1..^1] : text;
    }

    private static char? MatchingCloser(char opener)
    {
        foreach ((char open, char close) in DelimiterPairs)
        {
            if (open == opener)
                return close;
        }
        return null;
    }

    private static char? MatchingOpener(char closer)
    {
        foreach ((char open, char close) in DelimiterPairs)
        {
            if (close == closer)
                return open;
        }
        return null;
    }

    private static (int Opens, int Closes) CountDelimiters(string text, char opener, char closer)
    {
        int opens = 0;
        int closes = 0;
        foreach (char value in text)
        {
            if (value == opener)
                opens++;
            if (value == closer)
                closes++;
        }
        return (opens, closes);
    }

    private static bool IsEnclosingSamePair(string text, char delimiter)
    {
        int count = 0;
        int closingIndex = -1;
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] != delimiter)
                continue;
            count++;
            if (count == 2)
                closingIndex = index;
        }
        return count >= 2 && count % 2 == 0 && closingIndex == text.Length - 1;
    }

    private static bool IsEnclosingDistinctPair(string text, char open, char close)
    {
        int depth = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char value = text[index];
            if (value == open)
            {
                depth++;
            }
            else if (value == close)
            {
                depth--;
                if (depth < 0)
                    return false;
                if (depth == 0 && index != text.Length - 1)
                    return false;
            }
        }
        return depth == 0;
    }

    [GeneratedRegex(@"[ \t]*\r?\n+[ \t]*", RegexOptions.CultureInvariant)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"[ \t]*(?:\u2014{2,}|-{3,})[ \t]*", RegexOptions.CultureInvariant)]
    private static partial Regex DashRun();

    [GeneratedRegex(@"\.{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex DotRun();
}
