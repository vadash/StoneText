namespace StoneText.App.BookProcessing;

/// <summary>One spine XHTML document; the spine position is authoritative and never re-derived.</summary>
public sealed class Chapter
{
    public Chapter(
        int spineIndex,
        string sourceHref,
        string text,
        string? title = null,
        IReadOnlyList<int>? paragraphBreaks = null)
    {
        SpineIndex = spineIndex;
        SourceHref = sourceHref;
        Text = text;
        Title = title;
        ParagraphBreaks = paragraphBreaks ?? [];
    }

    /// <summary>Zero-based position in the spine.</summary>
    public int SpineIndex { get; }

    public int SpinePosition => SpineIndex + 1;

    public string SourceHref { get; }

    /// <summary>
    /// Exact text of the document's body content: text nodes concatenated in document order with
    /// no normalization or removal; head/title and script/style subtrees are not speech.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Offsets into <see cref="Text"/> where the source separates paragraphs: after a block-level
    /// element that contributed text and after a run of two or more line breaks. The text itself
    /// is never altered, so analysis spans stay valid. Ascending and distinct.
    /// </summary>
    public IReadOnlyList<int> ParagraphBreaks { get; }

    /// <summary>
    /// The document's head title, trimmed, or null when absent or empty. It is provenance for the
    /// checkpoint, never chunk text and never an ordering input.
    /// </summary>
    public string? Title { get; }

    public bool Included { get; private set; } = true;

    /// <summary>Changes the flag; the workflow's inclusion operation and the recovery restore are the only writers.</summary>
    internal void SetIncluded(bool included) => Included = included;
}
