namespace StoneText.App.BookProcessing;

/// <summary>One chapter in Calibre TXT order; the preamble has no title.</summary>
public sealed record CalibreChapter(
    int SpineIndex,
    int Start,
    string Text,
    string? Title,
    bool Linear = true,
    IReadOnlyList<string>? LandmarkTypes = null);

public sealed class CalibreTextException(string message) : Exception(message);

/// <summary>
/// Splits canonical Calibre TXT at the supplied standalone title lines without changing its text.
/// Missing, extra unmatched, or out-of-order titles fail; repeated titles are consumed in order.
/// Chapters with no readable body are skipped, so one illustration-only chapter cannot abort an import.
/// </summary>
public static class CalibreText
{
    public static IReadOnlyList<CalibreChapter> Parse(
        string text,
        IReadOnlyList<string> detectedChapterTitles)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(detectedChapterTitles);
        if (text.Contains('\r') || (text.Length > 0 && text[0] == '\uFEFF'))
            throw new CalibreTextException("Calibre text must use Unix newlines and no byte-order mark.");
        if (detectedChapterTitles.Count == 0)
            throw new CalibreTextException("Calibre detected no chapters.");

        var titles = new HashSet<string>(StringComparer.Ordinal);
        foreach (string title in detectedChapterTitles)
        {
            if (string.IsNullOrWhiteSpace(title))
                throw new CalibreTextException("Calibre returned an empty chapter title.");
            titles.Add(title);
        }

        var starts = new List<int>(detectedChapterTitles.Count);
        int nextTitle = 0;
        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            string line = text[lineStart..lineEnd];
            if (titles.Contains(line))
            {
                if (nextTitle == detectedChapterTitles.Count)
                    throw new CalibreTextException($"Calibre chapter title '{line}' occurs more than once in the text.");
                if (!string.Equals(line, detectedChapterTitles[nextTitle], StringComparison.Ordinal))
                    throw new CalibreTextException(
                        $"Calibre chapter title '{line}' is out of order; expected '{detectedChapterTitles[nextTitle]}'.");
                starts.Add(lineStart);
                nextTitle++;
            }

            if (newline < 0)
                break;
            lineStart = newline + 1;
        }

        if (nextTitle != detectedChapterTitles.Count)
            throw new CalibreTextException(
                $"Calibre chapter title '{detectedChapterTitles[nextTitle]}' is missing from the text.");

        var chapters = new List<CalibreChapter>(starts.Count + 1);
        string leading = text[..starts[0]];
        bool hasPreamble = leading.Length > 0 && !string.IsNullOrWhiteSpace(leading);
        if (hasPreamble)
            chapters.Add(new(0, 0, leading, null));
        for (int index = 0; index < starts.Count; index++)
        {
            int end = index + 1 < starts.Count ? starts[index + 1] : text.Length;
            int headingNewline = text.IndexOf('\n', starts[index]);
            int bodyStart = headingNewline < 0 || headingNewline >= end ? end : headingNewline + 1;
            if (!HasReadableText(text.AsSpan(bodyStart, end - bodyStart)))
                continue;
            int chapterStart = index == 0 && !hasPreamble ? 0 : starts[index];
            chapters.Add(new(chapters.Count, chapterStart, text[chapterStart..end], detectedChapterTitles[index]));
        }

        if (chapters.Count == 0)
            throw new CalibreTextException("Calibre detected no readable chapters.");
        return chapters;
    }

    private static bool HasReadableText(ReadOnlySpan<char> text)
    {
        foreach (char character in text)
        {
            if (char.IsLetterOrDigit(character))
                return true;
        }

        return false;
    }

    /// <summary>Starts of nonempty Calibre TXT paragraphs, including the first paragraph.</summary>
    public static IReadOnlyList<int> ParagraphStarts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var starts = new List<int>();
        bool paragraphStart = true;
        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            if (text.AsSpan(lineStart, lineEnd - lineStart).IsWhiteSpace())
            {
                paragraphStart = true;
            }
            else if (paragraphStart)
            {
                starts.Add(lineStart);
                paragraphStart = false;
            }

            if (newline < 0)
                break;
            lineStart = newline + 1;
        }
        return starts;
    }
}
