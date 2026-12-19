using System.Globalization;
using System.Text.RegularExpressions;

namespace StoneText.App.Text;

/// <summary>
/// Deterministic English text normalization applied before a provider receives a chunk. The rules
/// are pure: censored profanity is restored before any asterisk is stripped, redaction blocks
/// read as "redacted", URLs and email addresses are removed, semantic symbols become spoken
/// words (item counts, ranges, arrows, levels, degrees, equations, signed bonuses), context-aware
/// Roman numerals become numbers, common titles and abbreviations expand, a spaced ampersand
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

        string result = ProfanityUncensor.Uncensor(text);
        result = BlockRedaction().Replace(result, "redacted");
        result = ColonRedaction().Replace(result, ": redacted");
        result = StandaloneRedaction().Replace(result, "redacted");
        result = FullUrl().Replace(result, RemoveUrlMatch);
        result = WwwUrl().Replace(result, RemoveUrlMatch);
        result = Email().Replace(result, "");
        result = BareDomainPath().Replace(result, RemoveUrlMatch);
        result = KnownDomain().Replace(result, RemoveUrlMatch);
        result = BrokenScheme().Replace(result, "");
        result = result.Replace("\u203D", "?!", StringComparison.Ordinal);
        result = ItemMultiplier().Replace(result, " times ");
        result = TildeRange().Replace(result, " to ");
        result = Level().Replace(result, "Level $1");
        result = ExpandArrows(result);
        result = RomanContext().Replace(result, RomanMatch);
        result = Degrees().Replace(result, "$1 degrees");
        result = SpacedEquals().Replace(result, " equals ");
        result = Percent().Replace(result, PercentMatch);
        result = SignedPlus().Replace(result, "plus $1");
        result = Ratio().Replace(result, RatioMatch);
        result = Ampersand().Replace(result, "and");
        result = HashNumber().Replace(result, "number $1");
        foreach ((Regex pattern, string replacement) in Abbreviations)
            result = pattern.Replace(result, replacement);
        result = AllCaps().Replace(result, match => NormalizeShouting(result, match));
        return CleanSpacing(result);
    }

    /// <summary>Whether the text holds a URL, email address, or bare domain path. SpeechText asks
    /// this before dropping a dangling link-label line, so the link patterns live in one place.</summary>
    internal static bool ContainsLink(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return FullUrl().IsMatch(text) || WwwUrl().IsMatch(text) || Email().IsMatch(text)
            || BareDomainPath().IsMatch(text) || KnownDomain().IsMatch(text) || BrokenScheme().IsMatch(text);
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

    private static string RemoveUrlMatch(Match match)
    {
        string candidate = match.Value;
        int end = candidate.Length;
        while (end > 0 && candidate[end - 1] is '.' or ',' or ';' or ':' or '!' or '?')
            end--;
        return candidate[end..];
    }

    private static string ExpandArrows(string text)
    {
        if (!ArrowToken().IsMatch(text))
            return text;
        var builder = new System.Text.StringBuilder();
        int start = 0;
        for (int index = 0; index <= text.Length; index++)
        {
            if (index < text.Length && !IsArrowSegmentBoundary(text, index))
                continue;
            builder.Append(ExpandArrowsInSegment(text[start..index]));
            if (index < text.Length)
                builder.Append(text[index]);
            start = index + 1;
        }
        return builder.ToString();
    }

    private static bool IsArrowSegmentBoundary(string text, int index)
    {
        char value = text[index];
        if (value is not '.')
            return value is '!' or '?' or '\n';
        if (index == 0 || index + 1 >= text.Length)
            return true;
        if (char.IsDigit(text[index - 1]) && char.IsDigit(text[index + 1]))
            return false;
        if (!char.IsWhiteSpace(text[index + 1]))
            return false;
        int cursor = index + 1;
        while (cursor < text.Length && char.IsWhiteSpace(text[cursor]))
            cursor++;
        return cursor >= text.Length || char.IsUpper(text[cursor]);
    }

    private static string ExpandArrowsInSegment(string segment)
    {
        int count = Arrow().Count(segment);
        if (count == 0)
            return segment;
        return Arrow().Replace(segment, match =>
        {
            bool atStart = match.Index == 0;
            bool atEnd = match.Index + match.Length == segment.Length;
            if (count >= 2)
                return atStart || atEnd ? "" : ", ";
            bool termBefore = HasTermBefore(segment, match.Index);
            bool termAfter = HasTermAfter(segment, match.Index + match.Length);
            if (termBefore && termAfter)
                return " to ";
            return atStart || atEnd ? "" : " ";
        });
    }

    private static bool HasTermBefore(string segment, int index)
    {
        int cursor = index - 1;
        while (cursor >= 0 && char.IsWhiteSpace(segment[cursor]))
            cursor--;
        return cursor >= 0 && IsTermChar(segment[cursor]);
    }

    private static bool HasTermAfter(string segment, int index)
    {
        int cursor = index;
        while (cursor < segment.Length && char.IsWhiteSpace(segment[cursor]))
            cursor++;
        return cursor < segment.Length && IsTermChar(segment[cursor]);
    }

    private static bool IsTermChar(char value) =>
        char.IsLetterOrDigit(value) || value is ')' or ']' or '}';

    private static string CleanSpacing(string text)
    {
        string result = EmptyBrackets().Replace(text, "");
        result = SpaceBeforePunctuation().Replace(result, "$1");
        return DoubleSpace().Replace(result, " ");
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

    [GeneratedRegex(@"https?://[^\s<>)\]""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FullUrl();

    [GeneratedRegex(@"www\.[^\s<>)\]""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WwwUrl();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(
        @"(?:[A-Za-z0-9-]+\.)+(?:com|org|net|gg|io|me|co|ee|ly|be|tv|info|sk)/[^\s<>)\]""']*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareDomainPath();

    [GeneratedRegex(
        @"\b(?:discord\.gg|dsc\.gg|patreon\.com|royalroad\.com|scribblehub\.com|ko-fi\.com)(?:/[^\s<>)\]""']*)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KnownDomain();

    [GeneratedRegex(@"https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrokenScheme();

    [GeneratedRegex(@"[\u2588\u2593\u2592]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex BlockRedaction();

    [GeneratedRegex(@":\s*\*{3,}(?=[\s.,!?;:\]\)}""'’”]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ColonRedaction();

    [GeneratedRegex(@"(?<=^|[\s\[({""'‘“])\*{4,}(?=[\s.,!?;:\]\)}""'’”]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneRedaction();

    [GeneratedRegex(@"(?<=[\]\)\p{L}\p{N}])\s*\*\s*(?=\d+(?:\.\d+)?\b)", RegexOptions.CultureInvariant)]
    private static partial Regex ItemMultiplier();

    [GeneratedRegex(@"(?<=\d)\s*~\s*(?=\d)", RegexOptions.CultureInvariant)]
    private static partial Regex TildeRange();

    [GeneratedRegex(@"\s*(?:\u2192|\u2190|\u21D2|->|<-|=>|\u25BA|\u25B6|\u25B8)\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Arrow();

    [GeneratedRegex(@"(?:\u2192|\u2190|\u21D2|->|<-|=>|\u25BA|\u25B6|\u25B8)", RegexOptions.CultureInvariant)]
    private static partial Regex ArrowToken();

    [GeneratedRegex(@"\bLv\.?\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Level();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*\u00B0(?![CFK]\b)", RegexOptions.CultureInvariant)]
    private static partial Regex Degrees();

    [GeneratedRegex(@"(?<=\S)\s+=\s+(?=\S)", RegexOptions.CultureInvariant)]
    private static partial Regex SpacedEquals();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])\+\s*(\d+(?:\.\d+)?)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SignedPlus();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])#(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex HashNumber();

    [GeneratedRegex(@"\(\s*\)|\[\s*\]|\{\s*\}", RegexOptions.CultureInvariant)]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"\s+([,.!?;:])", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceBeforePunctuation();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex DoubleSpace();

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
