using System.Text;
using StoneText.App.BookProcessing;

namespace StoneText.App.Tests.Fixtures;

internal sealed record ScriptedCalibreBook(
    string Text,
    IReadOnlyList<CalibreChapter> Chapters,
    Exception? Failure = null,
    string? BookTitle = null,
    string? Author = null,
    string? Language = null,
    string? Publisher = null,
    byte[]? CoverBytes = null,
    string? CoverMediaType = null,
    string? CoverImagePath = null);

internal sealed class ScriptedCalibreImporter(params ScriptedCalibreBook[] books) : ICalibreImporter
{
    private readonly Queue<ScriptedCalibreBook> _books = new(books);

    public int CallCount { get; private set; }

    public List<(string EpubPath, string WorkDirectory, CancellationToken Token)> Calls { get; } = [];

    public CalibreImportResult Import(
        string epubPath,
        string workDirectory,
        CancellationToken cancellationToken = default)
    {
        Calls.Add((epubPath, workDirectory, cancellationToken));
        CallCount++;
        if (_books.Count == 0)
            throw new InvalidOperationException("The scripted Calibre importer has no remaining book.");
        ScriptedCalibreBook book = _books.Dequeue();
        if (book.Failure is not null)
            throw book.Failure;

        string root = Path.Combine(Path.GetFullPath(workDirectory), "calibre");
        Directory.CreateDirectory(root);
        string textPath = Path.Combine(root, "book.txt");
        string indexPath = Path.Combine(root, "chapters.json");
        File.WriteAllText(textPath, book.Text, new UTF8Encoding(false));
        CalibreChapterIndex.Write(indexPath, book.Chapters);
        return new CalibreImportResult(textPath, book.Text, book.Chapters)
        {
            ChapterIndexPath = indexPath,
            BookTitle = book.BookTitle,
            Author = book.Author,
            Language = book.Language,
            Publisher = book.Publisher,
            CoverBytes = book.CoverBytes,
            CoverMediaType = book.CoverMediaType,
            CoverImagePath = book.CoverImagePath,
        };
    }
}
