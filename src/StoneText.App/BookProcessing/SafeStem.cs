using System.Buffers;
using System.Text;

namespace StoneText.App.BookProcessing;

/// <summary>
/// Derives the safe book stem from the source EPUB file name. Windows-invalid and control
/// characters become <c>_</c>, trailing dots and spaces are stripped, an empty stem becomes
/// <c>book</c>, reserved DOS device names get a <c>book-</c> prefix, and the result is compacted
/// to at most 80 Unicode characters with the trailing and device rules reapplied.
/// </summary>
public static class SafeStem
{
    private const int MaxLength = 80;

    private static readonly SearchValues<char> InvalidCharacters = SearchValues.Create("<>:\"/\\|?*");

    public static string FromFileName(string sourceFileName) =>
        Sanitize(Path.GetFileNameWithoutExtension(sourceFileName));

    public static string Sanitize(string stem)
    {
        string replaced = ReplaceInvalid(stem);
        string trimmed = replaced.TrimEnd('.', ' ');
        if (trimmed.Length == 0)
            trimmed = "book";
        if (IsReservedDevice(trimmed))
            trimmed = "book-" + trimmed;

        string compacted = CompactToMaxLength(trimmed);
        string final = compacted.TrimEnd('.', ' ');
        if (final.Length == 0)
            final = "book";
        if (IsReservedDevice(final))
            final = "book-" + final;
        return final;
    }

    private static string ReplaceInvalid(string input)
    {
        // EnumerateRunes surfaces an unpaired surrogate as U+FFFD, which is itself a valid file
        // name character; a source name containing a lone surrogate is invalid as a whole, so
        // those replacement runes become underscores too.
        bool hasLoneSurrogate = HasLoneSurrogate(input);
        var builder = new StringBuilder(input.Length);
        foreach (Rune rune in input.EnumerateRunes())
        {
            bool invalid = Rune.IsControl(rune)
                || (rune.IsBmp && InvalidCharacters.Contains((char)rune.Value))
                || (hasLoneSurrogate && rune == Rune.ReplacementChar);
            builder.Append(invalid ? '_' : rune.ToString());
        }
        return builder.ToString();
    }

    private static bool HasLoneSurrogate(string input)
    {
        for (int i = 0; i < input.Length; i++)
        {
            if (char.IsHighSurrogate(input[i]))
            {
                if (i + 1 >= input.Length || !char.IsLowSurrogate(input[i + 1]))
                    return true;
                i++;
            }
            else if (char.IsLowSurrogate(input[i]))
            {
                return true;
            }
        }
        return false;
    }

    private static string CompactToMaxLength(string input)
    {
        int count = 0;
        var builder = new StringBuilder();
        foreach (Rune rune in input.EnumerateRunes())
        {
            if (count >= MaxLength)
                break;
            builder.Append(rune.ToString());
            count++;
        }
        return builder.ToString();
    }

    private static bool IsReservedDevice(string name)
    {
        string upper = name.ToUpperInvariant();
        return upper is "CON" or "PRN" or "AUX" or "NUL"
            || ((upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
                && upper.Length == 4 && upper[3] is >= '0' and <= '9');
    }
}
