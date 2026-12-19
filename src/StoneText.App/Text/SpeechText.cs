using System.Text;
using System.Text.RegularExpressions;

namespace StoneText.App.Text;

/// <summary>
/// The speech form of a planned chunk: trailing whitespace and punctuation are removed, except a
/// final <c>!</c> or <c>?</c> (and the quantity signs <c>%</c> and <c>‰</c>, whose spoken word is
/// part of the number's meaning), and interior line breaks are joined because OmniVoice deletes
/// newlines with no separator. The chunk boundary already carries the pause the export seam
/// supplies, and a local engine reads a trailing dash, comma, or ellipsis as a word or an
/// unintended pause. Only the text a provider synthesizes is shaped; the frozen chunk keeps its
/// exact source text and hash.
/// </summary>
internal static partial class SpeechText
{
    /// <summary>The chunk text a provider receives: no trailing whitespace or punctuation other
    /// than a final <c>!</c> or <c>?</c>; a trailing quantity sign stays; interior line breaks
    /// become a space after terminal punctuation or <c>". "</c> otherwise.</summary>
    public static string ForProvider(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int end = text.Length;
        while (end > 0)
        {
            Rune rune = LastRune(text, end, out int start);
            if (!Rune.IsWhiteSpace(rune)
                && (!Rune.IsPunctuation(rune) || rune.Value is '!' or '?' or '%' or '‰'))
                break;
            end = start;
        }
        string trimmed = end == text.Length ? text : text[..end];
        if (!trimmed.Contains('\n') && !trimmed.Contains('\r'))
            return trimmed;
        return LineBreak().Replace(trimmed, match => JoinLineBreak(trimmed, match));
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
        value is '.' or '!' or '?' or '…' or ':' or ';' or ',' or '—' or '–';

    private static bool IsClosingDelimiter(char value) =>
        value is '"' or '\'' or ')' or ']' or '}' or '”' or '’' or '»' or '›';

    /// <summary>The rune ending at <paramref name="end"/>, with the offset its UTF-16 pair starts at.</summary>
    private static Rune LastRune(string text, int end, out int start)
    {
        start = end - 1;
        if (char.IsLowSurrogate(text[start]) && start > 0 && char.IsHighSurrogate(text[start - 1]))
            start--;
        return Rune.GetRuneAt(text, start);
    }

    [GeneratedRegex(@"[ \t]*\r?\n+[ \t]*", RegexOptions.CultureInvariant)]
    private static partial Regex LineBreak();
}
