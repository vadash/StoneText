namespace StoneText.App.BookProcessing;

/// <summary>One spine XHTML document; the spine position is authoritative and never re-derived.</summary>
public sealed class Chapter
{
    public Chapter(int spineIndex, string sourceHref, string text)
    {
        SpineIndex = spineIndex;
        SourceHref = sourceHref;
        Text = text;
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

    public bool Included { get; set; } = true;
}
