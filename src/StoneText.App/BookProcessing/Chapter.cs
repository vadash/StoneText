namespace StoneText.App.BookProcessing;

/// <summary>One chapter in Calibre TXT order; the preamble has no title.</summary>
public sealed class Chapter
{
    public Chapter(int spineIndex, string text, string? title = null, bool included = true)
    {
        SpineIndex = spineIndex;
        Text = text;
        Title = title;
        Included = included;
    }

    /// <summary>Zero-based Calibre chapter order.</summary>
    public int SpineIndex { get; }

    public int SpinePosition => SpineIndex + 1;

    /// <summary>Exact extracted chapter text, including its navigation or detected heading when present.</summary>
    public string Text { get; }

    /// <summary>The EPUB navigation title or detected Calibre heading, or null for a preamble chapter.</summary>
    public string? Title { get; }

    public bool Included { get; private set; }

    /// <summary>Changes the flag; the workflow's inclusion operation and the recovery restore are the only writers.</summary>
    internal void SetIncluded(bool included) => Included = included;

    private static readonly string[] ExcludedTitles =
    [
        "title page",
        "copyright",
        "copyright page",
        "table of contents",
        "contents",
        "dedication",
        "also by",
        "about the author",
        "acknowledgments",
        "acknowledgements",
        "glossary",
        "index",
        "information",
        "synopsis",
        "author's note",
        "author note",
        "authors' note",
        "translator's note",
        "translator note",
        "cover",
        "cover page",
    ];

    private static readonly HashSet<string> ExcludedLandmarks = new(StringComparer.Ordinal)
    {
        "toc",
        "frontmatter",
        "backmatter",
        "titlepage",
        "copyright-page",
    };

    /// <summary>The import-time inclusion choice: front matter, back matter, and non-linear spine
    /// items start excluded, while the reader can toggle any chapter back on.</summary>
    internal static bool DefaultIncluded(
        string? title,
        string text,
        bool linear,
        IReadOnlyList<string>? landmarkTypes)
    {
        if (!linear)
            return false;
        if (landmarkTypes is not null
            && landmarkTypes.Any(type => ExcludedLandmarks.Contains(type.Trim().ToLowerInvariant())))
            return false;
        string normalized = NormalizeTitle(title);
        if (normalized.Length > 0 && ExcludedTitles.Any(phrase =>
                string.Equals(normalized, phrase, StringComparison.Ordinal)
                || (normalized.StartsWith(phrase, StringComparison.Ordinal)
                    && !char.IsLetter(normalized[phrase.Length]))))
            return false;
        // WebToEpub puts its source URL at the top of the information page, so a later mention is story text.
        if (HasWebToEpubSignature(text))
            return false;
        if (string.IsNullOrWhiteSpace(title))
            return CountWords(text) >= 10;
        return true;
    }

    private static bool HasWebToEpubSignature(string text)
    {
        const string marker = "Table of Contents URL:";
        int index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0 || index > 500)
            return false;
        string after = text[(index + marker.Length)..].TrimStart();
        return after.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || after.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "";
        string collapsed = string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Trim().TrimEnd('.', ':').Replace('\u2019', '\'').ToLowerInvariant();
    }

    private static int CountWords(string text)
    {
        int words = 0;
        bool inWord = false;
        bool wordHasLetterOrDigit = false;
        foreach (char character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                if (!inWord)
                {
                    inWord = true;
                    wordHasLetterOrDigit = false;
                }

                wordHasLetterOrDigit |= char.IsLetterOrDigit(character);
            }
            else if (inWord)
            {
                if (wordHasLetterOrDigit)
                    words++;
                inWord = false;
            }
        }

        if (inWord && wordHasLetterOrDigit)
            words++;
        return words;
    }
}
