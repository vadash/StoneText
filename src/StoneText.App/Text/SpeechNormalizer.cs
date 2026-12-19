using System.Globalization;
using System.Text.RegularExpressions;

namespace StoneText.App.Text;

/// <summary>
/// Deterministic English text normalization applied before a provider receives a chunk. The rules
/// are pure: context-aware Roman numerals become numbers, common titles and abbreviations expand,
/// URL hosts replace full addresses, stat shorthands become spoken words, a spaced ampersand
/// reads as "and", and shouting all-caps words become sentence case while known acronyms and
/// consonant-only abbreviations stay intact.
/// </summary>
internal static partial class SpeechNormalizer
{
    private static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal)
    {
        "FBI", "NASA", "NATO", "RPG", "AI", "HP", "MP", "XP", "NPC", "UI", "UK", "US", "USA",
        "CEO", "API", "URL", "PDF", "WAV", "MP3", "EPUB", "OPUS", "JSON", "HTML", "HTTP", "HTTPS",
        "CUDA", "CPU", "GPU", "RAM", "VIP", "UFO", "SWAT", "SOS", "ASAP", "FYI", "POV", "TTS",
        "STT", "LLM", "PhD", "HUD", "DPS", "MMO", "FAQ", "DVD", "TV", "PC", "OS", "ID", "MIA",
        "POW", "DIY", "GPS", "GIF", "JPEG", "PNG", "XML", "SQL", "IDE", "CLI", "SDK", "STR",
        "INT", "DEX", "CON", "WIS", "CHA", "AGI", "PER", "END", "VIT", "LUK", "EXP",
    };

    private static readonly (Regex Pattern, string Replacement)[] Abbreviations =
    [
        (WordStartRegex(@"(?<![A-Za-z0-9])e\.g\."), "for example"),
        (WordStartRegex(@"(?<![A-Za-z0-9])i\.e\."), "that is"),
        (WordStartRegex(@"(?<![A-Za-z])Prof\."), "Professor"),
        (WordStartRegex(@"(?<![A-Za-z])Sgt\."), "Sergeant"),
        (WordStartRegex(@"(?<![A-Za-z])Capt\."), "Captain"),
        (WordStartRegex(@"(?<![A-Za-z])Col\."), "Colonel"),
        (WordStartRegex(@"(?<![A-Za-z])Gen\."), "General"),
        (WordStartRegex(@"(?<![A-Za-z])Lt\."), "Lieutenant"),
        (WordStartRegex(@"(?<![A-Za-z])Mr\."), "Mister"),
        (WordStartRegex(@"(?<![A-Za-z])Mrs\."), "Missus"),
        (WordStartRegex(@"(?<![A-Za-z])Ms\."), "Mizz"),
        (WordStartRegex(@"(?<![A-Za-z])Dr\."), "Doctor"),
        (WordStartRegex(@"(?<![A-Za-z])vs\."), "versus"),
        (WordStartRegex(@"(?<![A-Za-z])etc\."), "et cetera"),
        (new Regex(@"(?<![A-Za-z])St\.", RegexOptions.CultureInvariant), "Saint"),
    ];

    /// <summary>The normalized form of one chunk; the same input always produces the same output.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
            return text;

        string result = RomanContext().Replace(text, RomanMatch);
        result = Url().Replace(result, UrlMatch);
        result = Percent().Replace(result, PercentMatch);
        result = Ratio().Replace(result, RatioMatch);
        result = Ampersand().Replace(result, "and");
        foreach ((Regex pattern, string replacement) in Abbreviations)
            result = pattern.Replace(result, replacement);
        result = AllCaps().Replace(result, match => NormalizeShouting(result, match));
        return result;
    }

    private static Regex WordStartRegex(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string RomanMatch(Match match)
    {
        string prefix = match.Groups["prefix"].Value;
        string roman = match.Groups["roman"].Value;
        if (roman.Equals("I", StringComparison.OrdinalIgnoreCase) && char.IsLower(prefix[0]))
            return match.Value;
        if (!TryParseRoman(roman, out int value))
            return match.Value;
        return prefix + " " + value.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryParseRoman(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
            return false;
        int total = 0;
        for (int index = 0; index < text.Length; index++)
        {
            int current = RomanValue(text[index]);
            if (current == 0)
                return false;
            int next = index + 1 < text.Length ? RomanValue(text[index + 1]) : 0;
            total += current < next ? -current : current;
        }
        if (total is < 1 or > 3999)
            return false;
        value = total;
        return string.Equals(ToRoman(total), text, StringComparison.OrdinalIgnoreCase);
    }

    private static int RomanValue(char symbol) => symbol switch
    {
        'I' or 'i' => 1,
        'V' or 'v' => 5,
        'X' or 'x' => 10,
        'L' or 'l' => 50,
        'C' or 'c' => 100,
        'D' or 'd' => 500,
        'M' or 'm' => 1000,
        _ => 0,
    };

    private static string ToRoman(int value)
    {
        (int Value, string Symbol)[] map =
        [
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"),
            (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        ];
        var builder = new System.Text.StringBuilder();
        foreach ((int part, string symbol) in map)
        {
            while (value >= part)
            {
                builder.Append(symbol);
                value -= part;
            }
        }
        return builder.ToString();
    }

    private static string UrlMatch(Match match)
    {
        string candidate = match.Value;
        int end = candidate.Length;
        while (end > 0 && candidate[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '}')
            end--;
        string address = candidate[..end];
        string trailing = candidate[end..];
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Host.Length > 0)
            return uri.Host + trailing;
        int scheme = address.IndexOf("//", StringComparison.Ordinal);
        string rest = scheme >= 0 ? address[(scheme + 2)..] : address;
        int stop = rest.IndexOfAny(['/', '?', '#']);
        string host = stop >= 0 ? rest[..stop] : rest;
        return host + trailing;
    }

    private static string PercentMatch(Match match)
    {
        string sign = match.Groups["sign"].Value;
        string spokenSign = sign switch
        {
            "+" => "plus ",
            "-" or "\u2212" => "minus ",
            _ => "",
        };
        return spokenSign + match.Groups["number"].Value + " percent";
    }

    private static string RatioMatch(Match match)
    {
        string prefix = match.Groups["prefix"].Value;
        string suffix = match.Groups["suffix"].Value;
        if (prefix.Length == 0 && suffix.Length == 0)
            return match.Value;
        return prefix + match.Groups["left"].Value + " of " + match.Groups["right"].Value + suffix;
    }

    private static string NormalizeShouting(string text, Match match)
    {
        string word = match.Groups["word"].Value;
        if (Acronyms.Contains(word) || !HasVowel(word))
            return word;
        int before = match.Index - 1;
        while (before >= 0 && char.IsWhiteSpace(text[before]))
            before--;
        bool sentenceStart = before < 0
            || text[before] is '.' or '!' or '?' or '\u2026' or ':' or '\n' or '"' or '(' or '[' or '{' or '\u2014' or '\u2013';
        string lower = word.ToLowerInvariant();
        return sentenceStart ? char.ToUpperInvariant(lower[0]) + lower[1..] : lower;
    }

    private static bool HasVowel(string word)
    {
        foreach (char value in word)
        {
            if (value is 'A' or 'E' or 'I' or 'O' or 'U' or 'Y')
                return true;
        }
        return false;
    }

    [GeneratedRegex(
        @"\b(?<prefix>Chapter|Part|Book|Act|Volume|Scene|Section|Canto|Episode|World\s+War|King|Queen|Pope|Emperor|Empress|Prince|Princess|Duke|Duchess|Count|Countess|Baron|Henry|Louis|Edward|Richard|George|Charles|Elizabeth|William|James|Philip|Frederick|Alexander|Peter|John|Paul|Innocent|Benedict|Gregory|Leo|Pius|Urban|Clement|Nicholas|Stephen)\s+(?<roman>[IVXLCDM]+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RomanContext();

    [GeneratedRegex(@"https?://[^\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])(?<sign>[+\-\u2212])?(?<number>\d+(?:\.\d+)?)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex Percent();

    [GeneratedRegex(
        @"(?<![\p{L}\p{N}_])(?<prefix>\b(?:HP|MP|XP|SP|EN|STR|DEX|CON|INT|WIS|CHA|AGI|PER|END|VIT|LUK|EXP|ATK|DEF|SPD|CRIT|Health|Mana|Stamina|Level|Lv\.?|Stats?|Points?|Ratio)\s*[:=]?\s*)?(?<left>\d+)\s*/\s*(?<right>\d+)(?<suffix>\s+(?:HP|MP|XP|SP|EN|STR|DEX|CON|INT|WIS|CHA|AGI|PER|END|VIT|LUK|EXP|ATK|DEF|SPD|CRIT|health|mana|stamina|ratio)\b)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ratio();

    [GeneratedRegex(@"(?<=\s)&(?=\s)", RegexOptions.CultureInvariant)]
    private static partial Regex Ampersand();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?<word>[A-Z]{4,})(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex AllCaps();
}
