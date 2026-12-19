namespace StoneText.App.BookProcessing;

/// <summary>
/// The end offset of the leading chapter heading line: leading whitespace is skipped, then
/// <see cref="Chapter.Title"/> must match exactly through a newline or end-of-text. Returns 0
/// when the title is missing or does not match. The heading stays in the text for offsets and
/// context but never keys online analysis, and chunk planning isolates it as its own narration.
/// </summary>
internal static class ChapterHeading
{
    /// <summary>
    /// The offset just after the leading chapter heading line, or 0 when the chapter carries no
    /// matching leading heading.
    /// </summary>
    public static int End(Chapter chapter)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        string? title = chapter.Title;
        if (string.IsNullOrEmpty(title))
            return 0;

        string text = chapter.Text;
        int lead = 0;
        while (lead < text.Length && char.IsWhiteSpace(text[lead]))
            lead++;

        if (string.Compare(text, lead, title, 0, title.Length, StringComparison.Ordinal) != 0)
            return 0;

        int end = lead + title.Length;
        return end >= text.Length || text[end] == '\n' ? end : 0;
    }
}
