using System.Text.RegularExpressions;

namespace StoneText.App.Text;

/// <summary>
/// Restores censored profanity before any asterisk is stripped, so a masked word reaches a
/// provider as the spoken word instead of the surviving letters. Only tokens that contain an
/// asterisk and whose surviving letters match a known profanity spelling in order are restored;
/// a token that starts with an asterisk is emphasis, never a mask, and a word without an
/// asterisk is never touched, so ordinary words cannot become false positives. Letter case is
/// preserved from the surviving letters: all capitals stay capitals and title case stays title.
/// </summary>
internal static partial class ProfanityUncensor
{
    private static readonly string[] Words =
    [
        "motherfucker", "motherfuckers", "motherfucking", "motherfuckin", "motherfuck",
        "clusterfuck", "clusterfucks",
        "fuckface", "fuckhead", "fuckin", "fucking", "fucked", "fucker", "fuckers", "fucks", "fuck",
        "bullshit", "apeshit", "batshit", "dipshit", "horseshit", "chickenshit", "shitfaced",
        "shitless", "shitstorm", "shithead", "shithole", "shitface", "shittin", "shitting", "shitted",
        "shittier", "shittiest", "shitty", "shits", "shit",
        "bitches", "bitchy", "bitchin", "bitching", "bitched", "bitch",
        "assholes", "asshole", "dumbasses", "dumbass", "badass", "jackass", "smartass", "fatass",
        "assed", "asses", "ass", "arseholes", "arsehole", "arses", "arse",
        "goddamned", "goddammit", "goddamnit", "goddamn", "damned", "dammit", "damnin", "damnit", "damn",
        "hells", "hell",
        "cunts", "cunt",
        "cocksucker", "cocks", "cock", "dickhead", "dicks", "dick",
        "pussies", "pussy", "pissin", "pissing", "pissed", "piss",
        "bastards", "bastard",
        "whores", "whore", "slutty", "sluts", "slut",
        "pricks", "prick", "twats", "twat", "wankers", "wanker", "wanking",
        "bollocks", "bollock", "craps", "crap", "titties", "tits", "tit",
        "retarded", "retard", "bloody", "buggers", "bugger",
        "douchebags", "douchebag", "douche", "skanks", "skank",
        "sexual", "sex", "killed", "killing", "killers", "killer", "kill",
        "rapists", "rapist", "raped", "rape", "porn",
        "naked", "murderers", "murderer", "murders", "murder", "suicides", "suicide",
    ];

    /// <summary>The text with every recognized masked profanity restored to its spoken spelling.</summary>
    public static string Uncensor(string text)
    {
        if (!text.Contains('*'))
            return text;
        return MaskedWord().Replace(text, match => Restore(match));
    }

    private static string Restore(Match match)
    {
        string token = match.Value;
        string? best = null;
        int bestScore = int.MaxValue;
        foreach (string word in Words)
        {
            if (!MatchesMask(token, word))
                continue;
            int score = Math.Abs(word.Length - token.Length);
            if (score < bestScore)
            {
                bestScore = score;
                best = word;
                if (score == 0)
                    break;
            }
        }
        return best is null ? token : ApplyCase(best, token);
    }

    private static bool MatchesMask(string token, string word)
    {
        string[] segments = token.Split('*', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        int position = 0;
        for (int index = 0; index < segments.Length; index++)
        {
            string segment = segments[index];
            int found = word.IndexOf(segment, position, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                return false;
            if (index == 0 && found != 0)
                return false;
            bool last = index == segments.Length - 1;
            if (last && !token.EndsWith('*'))
            {
                int endStart = word.Length - segment.Length;
                if (endStart < position
                    || !word.AsSpan(endStart).Equals(segment.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                position = word.Length;
                break;
            }
            position = found + segment.Length;
        }
        return true;
    }

    private static string ApplyCase(string word, string token)
    {
        bool anyLetter = false;
        bool allUpper = true;
        bool restLower = true;
        bool firstSeen = false;
        bool firstUpper = false;
        foreach (char value in token)
        {
            if (!char.IsLetter(value))
                continue;
            anyLetter = true;
            if (!char.IsUpper(value))
                allUpper = false;
            if (!firstSeen)
            {
                firstSeen = true;
                firstUpper = char.IsUpper(value);
            }
            else if (!char.IsLower(value))
            {
                restLower = false;
            }
        }
        if (!anyLetter)
            return word;
        if (allUpper)
            return word.ToUpperInvariant();
        if (firstUpper && restLower && word.Length > 0)
            return char.ToUpperInvariant(word[0]) + word[1..];
        return word;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9*])[A-Za-z][A-Za-z*]*\*[A-Za-z*]*", RegexOptions.CultureInvariant)]
    private static partial Regex MaskedWord();
}
