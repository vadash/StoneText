using System.Text;
using System.Text.RegularExpressions;

namespace StoneText.App.Conversion;

/// <summary>The verdict of one transcript comparison: the token word error rate, the fraction of
/// expected content words the longest common subsequence missed, and whether the chunk passes.
/// A chunk under eight expected words always passes, because short interjections transcribe too
/// unreliably for either measure to judge.</summary>
internal sealed record TranscriptAuditResult(
    double WordErrorRate,
    double MissingContentWordFraction,
    bool Passed,
    int ExpectedWords);

/// <summary>
/// Compares a Whisper transcript against the text a provider was asked to speak. Both sides pass
/// through one normalization: case is folded, punctuation is stripped, common contractions expand
/// to their full forms, and digits and ordinals become the English words a transcriber writes.
/// The gate then measures token word error rate with a forgiving substitution (tokens of four or
/// more letters match across an edit distance of two, so a misheard proper noun costs nothing)
/// and content-word coverage through the longest common subsequence over the longer expected
/// words. A chunk of at least eight expected words fails when the word error rate exceeds 0.25
/// or more than 0.20 of its content words are missing.
/// </summary>
internal static partial class TranscriptAudit
{
    internal const int MinWordsForGate = 8;

    internal const double MaxWordErrorRate = 0.25;

    internal const double MaxMissingContentWordFraction = 0.20;

    private const int MinContentWordLength = 4;

    private const int MaxNearMatchDistance = 2;

    private static readonly string[] SmallNumbers =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen",
        "nineteen",
    ];

    private static readonly string[] TensWords =
    [
        "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety",
    ];

    private static readonly Dictionary<string, string> ContractionExceptions = new(StringComparer.Ordinal)
    {
        ["don't"] = "do not",
        ["can't"] = "can not",
        ["won't"] = "will not",
        ["shan't"] = "shall not",
    };

    public static TranscriptAuditResult Compare(string expected, string transcript)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(transcript);
        var expectedWords = new List<string>(NormalizeWords(expected));
        var actualWords = new List<string>(NormalizeWords(transcript));
        double wer = expectedWords.Count == 0
            ? 0.0
            : EditDistance(expectedWords, actualWords) / (double)expectedWords.Count;
        double missing = MissingContentWordFraction(expectedWords, actualWords);
        bool passed = expectedWords.Count < MinWordsForGate
            || (wer <= MaxWordErrorRate && missing <= MaxMissingContentWordFraction);
        return new TranscriptAuditResult(wer, missing, passed, expectedWords.Count);
    }

    /// <summary>One normalized token stream: lowercase letters and digits, contractions expanded,
    /// punctuation dropped, and numbers written as the words a transcriber would produce.</summary>
    internal static IReadOnlyList<string> NormalizeWords(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string lowered = text.ToLowerInvariant().Replace('\u2019', '\'');
        string expanded = ExpandContractions(lowered);
        var words = new List<string>();
        foreach (string rawToken in LettersDigitsAndNumberMarks(expanded)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = rawToken.Trim(',', '.', '\'').Replace("'", "", StringComparison.Ordinal);
            if (token.Length == 0)
                continue;
            words.AddRange(NumberWords(token) ?? [token]);
        }
        return words;
    }

    private static string ExpandContractions(string text)
    {
        string result = ContractionException().Replace(
            text,
            match => ContractionExceptions[match.Value]);
        result = NotSuffix().Replace(result, " not");
        result = AreSuffix().Replace(result, " are");
        result = HaveSuffix().Replace(result, " have");
        result = WillSuffix().Replace(result, " will");
        result = WouldSuffix().Replace(result, " would");
        result = AmSuffix().Replace(result, " am");
        result = IsSuffix().Replace(result, " is");
        return result;
    }

    private static string LettersDigitsAndNumberMarks(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char value in text)
        {
            builder.Append(char.IsLetterOrDigit(value) || value is ',' or '.' or '\'' ? value : ' ');
        }
        return builder.ToString();
    }

    /// <summary>The English words for a numeric token, or null when the token is not numeric.</summary>
    private static List<string>? NumberWords(string token)
    {
        string trimmed = token.Trim(',', '.');
        if (trimmed.Length == 0)
            return null;

        string ordinalSuffix = "";
        string body = trimmed;
        if (body.Length > 2 && char.IsDigit(body[^3])
            && (body.EndsWith("st", StringComparison.Ordinal)
                || body.EndsWith("nd", StringComparison.Ordinal)
                || body.EndsWith("rd", StringComparison.Ordinal)
                || body.EndsWith("th", StringComparison.Ordinal))
            && body[..^2].All(char.IsDigit))
        {
            ordinalSuffix = body[^2..];
            body = body[..^2];
        }

        string digits = body.Replace(",", "", StringComparison.Ordinal);
        if (digits.All(char.IsDigit) && digits.Length > 0)
        {
            var words = CardinalWords(digits);
            if (words is null)
                return null;
            if (ordinalSuffix.Length > 0)
                words[^1] = OrdinalOf(words[^1]);
            return words;
        }

        int dot = digits.IndexOf('.');
        if (dot > 0 && dot < digits.Length - 1
            && digits[..dot].All(char.IsDigit) && digits[(dot + 1)..].All(char.IsDigit)
            && !digits[(dot + 1)..].Contains('.'))
        {
            List<string>? whole = CardinalWords(digits[..dot]);
            if (whole is null)
                return null;
            whole.Add("point");
            foreach (char digit in digits[(dot + 1)..])
                whole.Add(SmallNumbers[digit - '0']);
            return whole;
        }
        return null;
    }

    private static List<string>? CardinalWords(string digits)
    {
        if (!long.TryParse(digits, out long value) || value > 999_999_999)
            return null;
        return CardinalWords((long)value);
    }

    private static List<string> CardinalWords(long value)
    {
        if (value == 0)
            return ["zero"];
        var words = new List<string>();
        long millions = value / 1_000_000;
        long thousands = value % 1_000_000 / 1_000;
        long rest = value % 1_000;
        if (millions > 0)
        {
            words.AddRange(CardinalWords(millions));
            words.Add("million");
        }
        if (thousands > 0)
        {
            words.AddRange(CardinalWords(thousands));
            words.Add("thousand");
        }
        if (rest > 0)
            words.AddRange(UnderThousandWords((int)rest));
        return words;
    }

    private static List<string> UnderThousandWords(int value)
    {
        var words = new List<string>();
        int hundreds = value / 100;
        int rest = value % 100;
        if (hundreds > 0)
        {
            words.Add(SmallNumbers[hundreds]);
            words.Add("hundred");
        }
        if (rest >= 20)
        {
            words.Add(TensWords[rest / 10]);
            if (rest % 10 > 0)
                words.Add(SmallNumbers[rest % 10]);
        }
        else if (rest > 0)
        {
            words.Add(SmallNumbers[rest]);
        }
        return words;
    }

    private static string OrdinalOf(string word) => word switch
    {
        "one" => "first",
        "two" => "second",
        "three" => "third",
        "five" => "fifth",
        "eight" => "eighth",
        "nine" => "ninth",
        "twelve" => "twelfth",
        "twenty" => "twentieth",
        "thirty" => "thirtieth",
        "forty" => "fortieth",
        "fifty" => "fiftieth",
        "sixty" => "sixtieth",
        "seventy" => "seventieth",
        "eighty" => "eightieth",
        "ninety" => "ninetieth",
        _ => word + "th",
    };

    private static bool Matches(string expected, string actual) =>
        string.Equals(expected, actual, StringComparison.Ordinal)
        || (expected.Length >= MinContentWordLength
            && actual.Length >= MinContentWordLength
            && CharEditDistance(expected, actual) <= MaxNearMatchDistance);

    private static int EditDistance(List<string> expected, List<string> actual)
    {
        int[] previous = new int[actual.Count + 1];
        int[] current = new int[actual.Count + 1];
        for (int column = 0; column <= actual.Count; column++)
            previous[column] = column;
        for (int row = 1; row <= expected.Count; row++)
        {
            current[0] = row;
            for (int column = 1; column <= actual.Count; column++)
            {
                int substitution = previous[column - 1]
                    + (Matches(expected[row - 1], actual[column - 1]) ? 0 : 1);
                current[column] = Math.Min(
                    Math.Min(previous[column] + 1, current[column - 1] + 1),
                    substitution);
            }
            (previous, current) = (current, previous);
        }
        return previous[actual.Count];
    }

    private static double MissingContentWordFraction(
        List<string> expected, List<string> actual)
    {
        List<string> content = [.. expected.Where(word => word.Length >= MinContentWordLength)];
        if (content.Count == 0)
            return 0.0;
        int covered = LongestCommonSubsequence(content, actual);
        return 1.0 - covered / (double)content.Count;
    }

    private static int LongestCommonSubsequence(
        List<string> expected, List<string> actual)
    {
        int[] previous = new int[actual.Count + 1];
        int[] current = new int[actual.Count + 1];
        for (int row = 1; row <= expected.Count; row++)
        {
            for (int column = 1; column <= actual.Count; column++)
            {
                current[column] = Matches(expected[row - 1], actual[column - 1])
                    ? previous[column - 1] + 1
                    : Math.Max(previous[column], current[column - 1]);
            }
            (previous, current) = (current, previous);
        }
        return previous[actual.Count];
    }

    private static int CharEditDistance(string left, string right)
    {
        int[] previous = new int[right.Length + 1];
        int[] current = new int[right.Length + 1];
        for (int column = 0; column <= right.Length; column++)
            previous[column] = column;
        for (int row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (int column = 1; column <= right.Length; column++)
            {
                int substitution = previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1);
                current[column] = Math.Min(
                    Math.Min(previous[column] + 1, current[column - 1] + 1),
                    substitution);
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }

    [GeneratedRegex(@"\b(?:don't|can't|won't|shan't)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ContractionException();

    [GeneratedRegex(@"n't\b", RegexOptions.CultureInvariant)]
    private static partial Regex NotSuffix();

    [GeneratedRegex(@"'re\b", RegexOptions.CultureInvariant)]
    private static partial Regex AreSuffix();

    [GeneratedRegex(@"'ve\b", RegexOptions.CultureInvariant)]
    private static partial Regex HaveSuffix();

    [GeneratedRegex(@"'ll\b", RegexOptions.CultureInvariant)]
    private static partial Regex WillSuffix();

    [GeneratedRegex(@"'d\b", RegexOptions.CultureInvariant)]
    private static partial Regex WouldSuffix();

    [GeneratedRegex(@"'m\b", RegexOptions.CultureInvariant)]
    private static partial Regex AmSuffix();

    [GeneratedRegex(@"'s\b", RegexOptions.CultureInvariant)]
    private static partial Regex IsSuffix();
}
