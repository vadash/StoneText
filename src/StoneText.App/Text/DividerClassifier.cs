using System.Globalization;
using System.Text;

namespace StoneText.App.Text;

/// <summary>
/// What one source line is for chunk planning: spoken text, a line holding only sentence
/// punctuation and similar silent marks, or a decorative divider line. The distinction matters
/// because a divider earns a scene break pause after the preceding speech and a silent line
/// does not.
/// </summary>
internal enum LineKind
{
    Speech,
    SilentPunctuation,
    SceneBreak,
}

/// <summary>
/// Classifies one source line for chunk planning. Any letter or digit makes the line speech,
/// so short spoken lines such as "Oh" and "+0" stay spoken. With no letter or digit, an
/// ornament rune or a repeated or long dash makes a scene divider. Anything else visible, such
/// as ellipses, sentence marks, quotes, brackets, or a lone hyphen, is silent punctuation.
/// Whitespace, format characters, private use characters, and non-whitespace controls are
/// invisible and never decide the class.
/// </summary>
internal static class DividerClassifier
{
    public static LineKind Classify(ReadOnlySpan<char> line)
    {
        bool visible = false;
        bool ornament = false;
        bool quote = false;
        bool sentenceTerminal = false;
        bool longDash = false;
        int dashCount = 0;
        foreach (Rune rune in line.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
                continue;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category
                is UnicodeCategory.Format
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.Control)
            {
                continue;
            }
            visible = true;
            if (Rune.IsLetterOrDigit(rune))
                return LineKind.Speech;
            int value = rune.Value;
            if (value is '.' or '!' or '?' or '\u2026' or '\u2025')
                sentenceTerminal = true;
            if (category is UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
                || value is '"' or '\'')
            {
                quote = true;
            }
            if (category is UnicodeCategory.DashPunctuation)
            {
                dashCount++;
                if (value is 0x2014 or 0x2015 or 0x2E3A or 0x2E3B)
                    longDash = true;
            }
            if (category
                is UnicodeCategory.OtherSymbol
                or UnicodeCategory.MathSymbol
                or UnicodeCategory.ModifierSymbol
                || value
                    is '*' or '=' or '~' or '_' or '#' or '|' or '/' or '\\' or '%'
                    or '\u00B7' or '\u00AF' or '\u2015' or '\u2022' or '\u2042' or '\u23AF'
                    or '\u2619')
            {
                ornament = true;
            }
        }
        if (!visible)
            return LineKind.SilentPunctuation;
        if (ornament && !(quote && sentenceTerminal))
            return LineKind.SceneBreak;
        if (!quote && !sentenceTerminal && (longDash || dashCount >= 2))
            return LineKind.SceneBreak;
        return LineKind.SilentPunctuation;
    }
}
