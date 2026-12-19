using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StoneText.App.Persistence;

namespace StoneText.App.Text;

/// <summary>
/// The speech form of a planned chunk: invisible artifacts are removed, stacked combining marks
/// are flattened, leaked markup is stripped, standalone non-speech and dangling link-label lines
/// are dropped, typographic runs are normalized, interior line breaks are joined because
/// OmniVoice deletes newlines with no separator, the deterministic English normalizer (which
/// restores censored profanity, reads redactions, removes links, and expands semantic symbols)
/// and the active pronunciation lexicon run, inline markup and remaining non-spoken symbols are
/// stripped, and only dangling trailing commas, colons, dashes, and ellipses are trimmed.
/// Terminal periods, question marks, and exclamation marks stay because providers use them for
/// cadence, and the quantity signs <c>%</c> and <c>‰</c> stay because their spoken word is part
/// of the number's meaning. Only the text a provider synthesizes is shaped; the frozen chunk
/// keeps its exact source text and hash.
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
        cleaned = DeZalgo(cleaned);
        cleaned = StripLeakedHtml(cleaned);
        cleaned = DropNonSpeechLines(cleaned);
        cleaned = NormalizeTypography(cleaned);
        cleaned = BacktickApostrophe().Replace(cleaned, "'");
        cleaned = JoinLineBreaks(cleaned);
        cleaned = SpeechNormalizer.Normalize(cleaned);
        cleaned = StripInlineSymbols(cleaned);
        cleaned = TidyPunctuation(cleaned);
        cleaned = TrimEdgesAndEnclosingPairs(cleaned);
        cleaned = (lexicon ?? PronunciationLexicon.Empty).Apply(cleaned, providerId);
        return cleaned.Trim();
    }

    private static string RemoveInvisible(string text)
    {
        bool needsCleanup = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (NeedsInvisibleCleanup(rune))
            {
                needsCleanup = true;
                break;
            }
        }
        if (!needsCleanup)
            return text;
        var builder = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value == 0x2011)
                builder.Append('-');
            else if (IsNonBreakingSpace(rune.Value))
                builder.Append(' ');
            else if (!NeedsInvisibleCleanup(rune))
                builder.Append(rune);
        }
        return builder.ToString();
    }

    private static bool NeedsInvisibleCleanup(Rune rune)
    {
        if (rune.Value == 0x2011 || IsNonBreakingSpace(rune.Value))
            return true;
        UnicodeCategory category = Rune.GetUnicodeCategory(rune);
        return category is UnicodeCategory.Format or UnicodeCategory.PrivateUse
            || category == UnicodeCategory.Control && !Rune.IsWhiteSpace(rune);
    }

    private static bool IsNonBreakingSpace(int value) =>
        value == 0x00A0 || value is >= 0x2000 and <= 0x200A
            || value is 0x202F or 0x205F or 0x3000;

    private static string DeZalgo(string text)
    {
        bool hasMarks = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
            {
                hasMarks = true;
                break;
            }
        }
        if (!hasMarks)
            return text;
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        Rune? baseRune = null;
        var marks = new List<Rune>();
        foreach (Rune rune in decomposed.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
            {
                marks.Add(rune);
                continue;
            }
            FlushZalgoGroup(builder, baseRune, marks);
            marks.Clear();
            baseRune = rune;
        }
        FlushZalgoGroup(builder, baseRune, marks);
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static void FlushZalgoGroup(StringBuilder builder, Rune? baseRune, List<Rune> marks)
    {
        bool stripMarks = marks.Count > 1;
        if (!stripMarks)
        {
            foreach (Rune mark in marks)
            {
                if (mark.Value is >= 0x0334 and <= 0x0338 || mark.Value == 0x0489)
                {
                    stripMarks = true;
                    break;
                }
            }
        }
        if (baseRune is { } value)
            builder.Append(value);
        if (!stripMarks)
        {
            foreach (Rune mark in marks)
                builder.Append(mark);
        }
    }

    private static string StripLeakedHtml(string text)
    {
        string result = NumericSuperscript().Replace(text, "");
        result = LeakedTag().Replace(result, "");
        return HtmlEntity().Replace(result, EntityMatch);
    }

    private static string EntityMatch(Match match)
    {
        if (match.Groups["name"].Success)
        {
            return match.Groups["name"].Value.ToLowerInvariant() switch
            {
                "nbsp" => " ",
                "amp" => "&",
                "lt" => "<",
                "gt" => ">",
                "quot" => "\"",
                "apos" => "'",
                "mdash" => "\u2014",
                "ndash" => "\u2013",
                "hellip" => "\u2026",
                _ => match.Value,
            };
        }
        bool hex = match.Groups["hex"].Success;
        string digits = hex ? match.Groups["hex"].Value : match.Groups["dec"].Value;
        if (!int.TryParse(digits, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out int scalar)
            || scalar < 1 || scalar > 0x10FFFF || scalar is >= 0xD800 and <= 0xDFFF
            || scalar <= 0x1F && scalar is not (0x09 or 0x0A or 0x0B or 0x0C or 0x0D))
            return "";
        return char.ConvertFromUtf32(scalar);
    }

    private static string DropNonSpeechLines(string text)
    {
        if (!text.Contains('\n'))
        {
            if (DividerClassifier.Classify(text.AsSpan()) != LineKind.Speech)
                return "";
            return IsDanglingLinkLabel(text) ? "" : text;
        }
        var kept = new List<string>();
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            if (line.AsSpan().IsWhiteSpace() || line.Length == 0)
            {
                kept.Add(line);
                continue;
            }
            if (DividerClassifier.Classify(line.AsSpan()) != LineKind.Speech)
                continue;
            if (IsDanglingLinkLabel(line))
                continue;
            kept.Add(line);
        }
        return string.Join("\n", kept);
    }

    private static bool IsDanglingLinkLabel(string line)
    {
        if (!LinkishToken().IsMatch(line))
            return false;
        string stripped = SpeechNormalizer.Normalize(line).Trim();
        return stripped.Length == 0 || LinkLabel().IsMatch(stripped);
    }

    private static string StripInlineSymbols(string text)
    {
        string result = text.Replace("*", "", StringComparison.Ordinal);
        result = SymbolSmash().Replace(result, "");
        result = LeadingBarPair().Replace(result, "");
        result = TrailingBarPair().Replace(result, "");
        result = BarPair().Replace(result, ", ");
        result = EdgeUnderscore().Replace(result, "");
        result = DoubleUnderscore().Replace(result, "");
        result = result.Replace('_', ' ');
        result = LeadingAt().Replace(result, "$1");
        foreach (char wrapper in "\u300C\u300D\u300E\u300F\u3008\u3009\u300A\u300B\u3010\u3011[]{}")
            result = result.Replace(wrapper.ToString(), "", StringComparison.Ordinal);
        return StripSymbolRunes(result);
    }

    private static string StripSymbolRunes(string text)
    {
        bool needsStrip = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (ShouldStripSymbolRune(rune))
            {
                needsStrip = true;
                break;
            }
        }
        if (!needsStrip)
            return text;
        var builder = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!ShouldStripSymbolRune(rune))
                builder.Append(rune);
        }
        return builder.ToString();
    }

    private static bool ShouldStripSymbolRune(Rune rune)
    {
        if (Rune.GetUnicodeCategory(rune)
            is UnicodeCategory.OtherSymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.MathSymbol)
        {
            return true;
        }
        return rune.Value is '~' or '^' or '`' or '|' or '<' or '>' or '#'
            or 0x2020 or 0x2021 or 0x00A7 or 0x00B6;
    }

    private static string TidyPunctuation(string text)
    {
        string result = EmptyParens().Replace(text, "");
        result = SpaceBeforePunctuation().Replace(result, "$1");
        result = RepeatedComma().Replace(result, ", ");
        result = OpeningParenSpace().Replace(result, "(");
        result = ClosingParenSpace().Replace(result, ")");
        result = result.Replace('\t', ' ');
        return MultiSpace().Replace(result, " ");
    }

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
        while (start < end
            && (char.IsWhiteSpace(text[start])
                || text[start] is ',' or ';' or ':' or '\u2014' or '\u2013' or '\u2026'))
        {
            start++;
        }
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

    [GeneratedRegex(@"<sup\b[^>]*>\s*\d{1,3}\s*</sup>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumericSuperscript();

    [GeneratedRegex(
        @"</?(?:sup|sub|br|p|div|span|i|em|b|strong|a|hr|table|tr|td|th|h[1-6]|blockquote|img|font|center)\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeakedTag();

    [GeneratedRegex(
        @"&(?:(?<name>nbsp|amp|lt|gt|quot|apos|mdash|ndash|hellip)|#(?<dec>\d+)|#[xX](?<hex>[0-9A-Fa-f]+));",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlEntity();

    [GeneratedRegex(
        @"(?:https?://|www\.|@|(?:[A-Za-z0-9-]+\.)+(?:com|org|net|gg|io|me|co|ee|ly|be|tv|info|sk)/|\b(?:discord\.gg|dsc\.gg|patreon\.com|royalroad\.com|scribblehub\.com|ko-fi\.com)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkishToken();

    [GeneratedRegex(@"^\p{L}[\p{L} \-']{0,60}:[.!?;:,]*$", RegexOptions.CultureInvariant)]
    private static partial Regex LinkLabel();

    [GeneratedRegex(@"(?<=\p{L})`(?=\p{L})", RegexOptions.CultureInvariant)]
    private static partial Regex BacktickApostrophe();

    [GeneratedRegex(@"(?=[!@#$%^&*+=~`|\\<>]*[@#$%^&*+=~`|\\<>])[!@#$%^&*+=~`|\\<>]{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolSmash();

    [GeneratedRegex(@"^\s*\|\|\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingBarPair();

    [GeneratedRegex(@"\s*\|\|\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingBarPair();

    [GeneratedRegex(@"\|\|", RegexOptions.CultureInvariant)]
    private static partial Regex BarPair();

    [GeneratedRegex(@"(?<!\w)_+|_+(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex EdgeUnderscore();

    [GeneratedRegex(@"_{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex DoubleUnderscore();

    [GeneratedRegex(@"(^|\s)@(?=[\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingAt();

    [GeneratedRegex(@"\(\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex EmptyParens();

    [GeneratedRegex(@"\s+([,.!?;:%])", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceBeforePunctuation();

    [GeneratedRegex(@"(?:,\s*){2,}", RegexOptions.CultureInvariant)]
    private static partial Regex RepeatedComma();

    [GeneratedRegex(@"\(\s+", RegexOptions.CultureInvariant)]
    private static partial Regex OpeningParenSpace();

    [GeneratedRegex(@"\s+\)", RegexOptions.CultureInvariant)]
    private static partial Regex ClosingParenSpace();

    [GeneratedRegex(@"[ ]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpace();
}
