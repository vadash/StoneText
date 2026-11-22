using System.Text.RegularExpressions;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts pre-merge frequency cull as a pure offline filter: characters whose name
/// variations appear fewer than the threshold in the text are hallucinated or ultra-minor
/// and never reach the merge vote. Whole-word matching only, so a substring inside another
/// word never counts. Variations shorter than three characters never count. A character
/// flagged as the first-person narrator in a block chapter survives regardless, because the
/// story is told in its voice even when the name rarely appears. The cull never empties the
/// roster: a text that mentions nobody at threshold still assigns downstream.
/// </summary>
public static partial class FrequencyCull
{
    public const int Threshold = 3;

    public static IReadOnlyList<OnlineCharacter> Cull(
        IReadOnlyList<OnlineCharacter> characters,
        string fullText)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(fullText);
        string haystack = fullText.ToLowerInvariant();
        var kept = new List<OnlineCharacter>(characters.Count);
        foreach (OnlineCharacter character in characters)
        {
            if (character.ViewpointChapters.Count > 0)
            {
                kept.Add(character);
                continue;
            }

            int mentions = 0;
            foreach (string variation in character.Variations)
            {
                if (variation.Length < 3)
                {
                    continue;
                }

                mentions += CountWholeWord(haystack, variation.ToLowerInvariant());
                if (mentions >= Threshold)
                {
                    break;
                }
            }
            if (mentions >= Threshold)
            {
                kept.Add(character);
            }
        }

        return kept.Count > 0 ? kept : characters.ToList();
    }

    internal static int CountWholeWord(string haystack, string needle)
    {
        int count = 0;
        int start = 0;
        while (start <= haystack.Length - needle.Length)
        {
            int index = haystack.IndexOf(needle, start, StringComparison.Ordinal);
            if (index < 0)
            {
                break;
            }

            if (IsBoundary(haystack, index - 1) && IsBoundary(haystack, index + needle.Length))
            {
                count++;
            }

            start = index + needle.Length;
        }

        return count;
    }

    private static bool IsBoundary(string text, int index)
    {
        if (index < 0 || index >= text.Length)
        {
            return true;
        }

        char edge = text[index];
        return !(char.IsLetterOrDigit(edge) || edge == '_');
    }
}
