namespace StoneText.App.BookProcessing;

/// <summary>One chapter in Calibre TXT order; the preamble has no title.</summary>
public sealed record CalibreChapter(int SpineIndex, string Text, string? Title);

public sealed class CalibreTextException(string message) : Exception(message);

/// <summary>
/// Splits canonical Calibre TXT at the detected standalone title lines without changing its text.
/// Missing, duplicate, out-of-order, or empty chapters fail instead of falling back to EPUB parsing.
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
            if (!titles.Add(title))
                throw new CalibreTextException($"Calibre returned the chapter title '{title}' more than once.");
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
        if (starts[0] > 0)
        {
            string preamble = text[..starts[0]];
            if (string.IsNullOrWhiteSpace(preamble))
                throw new CalibreTextException("Calibre text has an empty preamble.");
            chapters.Add(new(0, preamble, null));
        }
        for (int index = 0; index < starts.Count; index++)
        {
            int end = index + 1 < starts.Count ? starts[index + 1] : text.Length;
            int headingNewline = text.IndexOf('\n', starts[index]);
            int bodyStart = headingNewline < 0 || headingNewline >= end ? end : headingNewline + 1;
            if (string.IsNullOrWhiteSpace(text[bodyStart..end]))
                throw new CalibreTextException($"Calibre chapter '{detectedChapterTitles[index]}' has no text.");
            chapters.Add(new(chapters.Count, text[starts[index]..end], detectedChapterTitles[index]));
        }
        return chapters;
    }
}
