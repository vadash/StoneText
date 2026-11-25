namespace StoneText.App.BookProcessing;

/// <summary>Converts one EPUB once into canonical TXT and its detected chapter index.</summary>
public interface ICalibreImporter
{
    CalibreImportResult Import(
        string epubPath,
        string workDirectory,
        CancellationToken cancellationToken = default);
}

public sealed record CalibreImportResult(
    string TextPath,
    string Text,
    IReadOnlyList<CalibreChapter> Chapters);

