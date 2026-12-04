using System.Text;

namespace StoneText.App.Text;

/// <summary>
/// The speech form of a planned chunk: trailing whitespace and punctuation are removed, except a
/// final <c>!</c> or <c>?</c> (and the quantity signs <c>%</c> and <c>‰</c>, whose spoken word is
/// part of the number's meaning). The chunk boundary already carries the pause the export seam
/// supplies, and a local engine reads a trailing dash, comma, or ellipsis as a word or an
/// unintended pause. Only the text a provider synthesizes is shaped; the frozen chunk keeps its
/// exact source text and hash.
/// </summary>
internal static class SpeechText
{
    /// <summary>The chunk text a provider receives: no trailing whitespace or punctuation other
    /// than a final <c>!</c> or <c>?</c>; a trailing quantity sign stays.</summary>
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
        return end == text.Length ? text : text[..end];
    }

    /// <summary>The rune ending at <paramref name="end"/>, with the offset its UTF-16 pair starts at.</summary>
    private static Rune LastRune(string text, int end, out int start)
    {
        start = end - 1;
        if (char.IsLowSurrogate(text[start]) && start > 0 && char.IsHighSurrogate(text[start - 1]))
            start--;
        return Rune.GetRuneAt(text, start);
    }
}
