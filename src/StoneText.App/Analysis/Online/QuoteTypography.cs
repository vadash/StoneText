namespace StoneText.App.Analysis.Online;

/// <summary>
/// Universal straight-quote typography: a straight quote opens only at a boundary and a
/// digit-led mark inside quotes is a measurement. Shared by sentence splitting and
/// utterance keying so both agree on what counts as dialogue.
/// </summary>
internal static class QuoteTypography
{
    /// <summary>
    /// Tracks one straight quote mark against the binary open state: returns true when the
    /// mark opens or closes (the caller toggles its depth) and false when the mark is a
    /// measurement or stray closer that leaves the state untouched.
    /// </summary>
    internal static bool TrackStraight(string text, int position, ref bool open)
    {
        if (open)
        {
            if (IsInchMark(text, position))
            {
                return false;
            }

            open = false;
            return true;
        }

        if (CanOpenStraightQuote(text, position))
        {
            open = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a straight quote may open here: line start or after whitespace/opening
    /// punctuation, followed by a non-whitespace character. A mark after a letter, digit,
    /// comma, or period (5'2", Hello.") is a measurement or a stray closer, never an opener.
    /// </summary>
    internal static bool CanOpenStraightQuote(string text, int position)
    {
        if (position + 1 >= text.Length || char.IsWhiteSpace(text[position + 1]))
        {
            return false;
        }

        if (position == 0 || char.IsWhiteSpace(text[position - 1]))
        {
            return true;
        }

        return text[position - 1] is '(' or '[' or '{' or '—' or '–' or '-' or '/' or '"' or '“' or '«' or '„' or '‘' or '‹';
    }

    /// <summary>
    /// Whether a straight quote inside open quotes is an inch mark: preceded by a digit
    /// and followed by whitespace plus a lowercase letter (5'2" tall), or preceded by a
    /// digit-plus-apostrophe (5'2"). Either way it never closes the dialogue.
    /// </summary>
    internal static bool IsInchMark(string text, int position)
    {
        if (position >= 2 && text[position - 1] == '\'' && char.IsDigit(text[position - 2]))
        {
            return true;
        }

        if (position <= 0 || !char.IsDigit(text[position - 1]))
        {
            return false;
        }

        int next = position + 1;
        while (next < text.Length && char.IsWhiteSpace(text[next]))
        {
            next++;
        }

        return next < text.Length && char.IsLower(text[next]);
    }
}
