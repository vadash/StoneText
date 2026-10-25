using System.Text;

namespace StoneText.App.Text;

/// <summary>
/// The application's character-count policy: limits expressed in Unicode characters count scalar
/// values, matching the worker's Python <c>len()</c>. Counting UTF-16 code units would reject
/// valid astral-character text and split longer than the policy allows.
/// </summary>
internal static class UnicodeText
{
    public static int ScalarCount(ReadOnlySpan<char> text)
    {
        int count = 0;
        foreach (Rune _ in text.EnumerateRunes())
            count++;
        return count;
    }

    public static int ScalarCount(string text) => ScalarCount(text.AsSpan());
}
