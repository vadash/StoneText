namespace StoneText.App.BookProcessing;

/// <summary>Converts one EPUB once into canonical TXT and its navigation-or-detected chapter index.</summary>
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
    IReadOnlyList<CalibreChapter> Chapters)
{
    public required string ChapterIndexPath { get; init; }

    public string? BookTitle { get; init; }

    public string? Author { get; init; }

    public string? Language { get; init; }

    public string? Publisher { get; init; }

    public byte[]? CoverBytes { get; init; }

    public string? CoverMediaType { get; init; }

    public string? CoverImagePath { get; init; }
}

public static class CalibreChapterIndex
{
    public const int CurrentSchemaVersion = 1;

    public static void Write(string path, IReadOnlyList<CalibreChapter> chapters)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(chapters);
        var payload = new
        {
            schema_version = CurrentSchemaVersion,
            chapters = chapters.Select(chapter => new
            {
                spine_index = chapter.SpineIndex,
                title = chapter.Title,
                start = chapter.Start,
                length = chapter.Text.Length,
            }),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(payload), new System.Text.UTF8Encoding(false));
    }
}

