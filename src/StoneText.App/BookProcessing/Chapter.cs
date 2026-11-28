namespace StoneText.App.BookProcessing;

/// <summary>One chapter in Calibre TXT order; the preamble has no title.</summary>
public sealed class Chapter
{
    public Chapter(int spineIndex, string text, string? title = null)
    {
        SpineIndex = spineIndex;
        Text = text;
        Title = title;
    }

    /// <summary>Zero-based Calibre chapter order.</summary>
    public int SpineIndex { get; }

    public int SpinePosition => SpineIndex + 1;

    /// <summary>Exact Calibre TXT chapter text, including its navigation or detected heading when present.</summary>
    public string Text { get; }

    /// <summary>The EPUB navigation title or detected Calibre heading, or null for a preamble chapter.</summary>
    public string? Title { get; }

    public bool Included { get; private set; } = true;

    /// <summary>Changes the flag; the workflow's inclusion operation and the recovery restore are the only writers.</summary>
    internal void SetIncluded(bool included) => Included = included;
}
