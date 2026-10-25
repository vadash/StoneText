using StoneText.App.BookProcessing;

namespace StoneText.App.Workspace;

/// <summary>
/// The final audiobook location under the DATA root: <c>&lt;DATA&gt;/books/&lt;stem&gt;--&lt;uuid&gt;/</c>.
/// The stem is the import-time safe stem and the UUID is the conversion identity, so same-name
/// books never share a location; a pre-existing path is a collision the export refuses to
/// overwrite. The folder name and relative record path are derived here only.
/// </summary>
internal static class BookOutput
{
    public const string RootFolderName = "books";

    public static string BooksParent(string dataRoot) => Path.Combine(dataRoot, RootFolderName);

    public static string FolderName(string bookStem, string conversionId)
    {
        if (string.IsNullOrEmpty(conversionId)
            || conversionId is "." or ".."
            || conversionId.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            throw new InvalidOperationException($"The conversion identity is not a safe folder name: '{conversionId}'.");
        }
        return new NamingPlan(bookStem, conversionId).FolderName;
    }

    public static string DirectoryFor(string booksParent, string bookStem, string conversionId) =>
        Path.Combine(booksParent, FolderName(bookStem, conversionId));

    /// <summary>The record-relative audio path, relative to the DATA root.</summary>
    public static string RelativeAudioPath(string folderName, string fileName) =>
        $"{RootFolderName}/{folderName}/{fileName}";
}
