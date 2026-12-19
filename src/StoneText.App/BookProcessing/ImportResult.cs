using StoneText.App.Workspace;

namespace StoneText.App.BookProcessing;

/// <summary>
/// Outcome of one fresh import: the conversion identity, its owned work tree, provenance, safe
/// naming inputs, and the Calibre-ordered chapters with inclusion state. The work tree, not a path
/// string, is what this hands on, so every later path comes from its owner.
/// </summary>
public sealed class ImportResult
{
    internal ImportResult(
        string conversionId,
        string originalFileName,
        string bookStem,
        ConversionWorkTree tree,
        IReadOnlyList<Chapter> chapters,
        string sourceSha256,
        string? bookTitle = null,
        string? author = null,
        string? language = null,
        string? publisher = null,
        byte[]? coverBytes = null,
        string? coverMediaType = null,
        string? coverImagePath = null)
    {
        ConversionId = conversionId;
        OriginalFileName = originalFileName;
        BookStem = bookStem;
        Tree = tree;
        Chapters = chapters;
        SourceSha256 = sourceSha256;
        BookTitle = bookTitle;
        Author = author;
        Language = language;
        Publisher = publisher;
        CoverBytes = coverBytes;
        CoverMediaType = coverMediaType;
        CoverImagePath = coverImagePath;
        Naming = new NamingPlan(bookStem, conversionId);
    }

    /// <summary>Canonical lowercase UUID identifying this conversion.</summary>
    public string ConversionId { get; }

    /// <summary>Original source file name, kept as provenance; the stem never replaces it.</summary>
    public string OriginalFileName { get; }

    public string BookStem { get; }

    /// <summary>The conversion's owned work tree: the only source of a path inside it.</summary>
    internal ConversionWorkTree Tree { get; }

    public NamingPlan Naming { get; }

    public IReadOnlyList<Chapter> Chapters { get; }

    /// <summary>
    /// The included chapters in Calibre order. Analysis and speech both take this list, so the text
    /// that is analyzed and the chunks that are planned cannot disagree about the included set.
    /// </summary>
    public IReadOnlyList<Chapter> IncludedChapters => Chapters.Where(chapter => chapter.Included).ToArray();

    /// <summary>
    /// Lowercase hex SHA-256 of the source EPUB bytes, computed during import. It is provenance
    /// for the checkpoint; the EPUB itself is not needed after the import.
    /// </summary>
    public string SourceSha256 { get; }

    /// <summary>OPF book title when the package declares one; the file stem stays the naming input.</summary>
    public string? BookTitle { get; }

    public string? Author { get; }

    public string? Language { get; }

    public string? Publisher { get; }

    /// <summary>Cover image bytes from the package, when it declares a cover.</summary>
    public byte[]? CoverBytes { get; }

    public string? CoverMediaType { get; }

    /// <summary>The cover entry path inside the source package.</summary>
    public string? CoverImagePath { get; }
}
