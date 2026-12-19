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

    public static string MetadataFileName(string folderName) => NamingPlan.MetadataNameFor(folderName);

    /// <summary>The metadata copy beside the audio parts.</summary>
    public static string AudioMetadataPath(string booksParent, string folderName) =>
        Path.Combine(booksParent, folderName, MetadataFileName(folderName));

    /// <summary>The metadata copy one level above the book folder, so it survives deleting the audio.</summary>
    public static string ParentMetadataPath(string booksParent, string folderName) =>
        Path.Combine(booksParent, MetadataFileName(folderName));

    /// <summary>The cover image copy inside the book folder, beside the audio parts.</summary>
    public static string CoverPath(string booksParent, string folderName, string coverFileName) =>
        Path.Combine(booksParent, folderName, coverFileName);

    /// <summary>The single-file M4B book name inside the book folder, from the frozen book stem.</summary>
    public static string M4bFileName(string bookStem) => bookStem + ".m4b";

    /// <summary>The single-file M4B book inside the book folder.</summary>
    public static string M4bPath(string booksParent, string folderName, string bookStem) =>
        Path.Combine(booksParent, folderName, M4bFileName(bookStem));

    /// <summary>The record-relative audio path, relative to the DATA root.</summary>
    public static string RelativeAudioPath(string folderName, string fileName) =>
        $"{RootFolderName}/{folderName}/{fileName}";

    public static string RelativeAudioMetadataPath(string folderName) =>
        $"{RootFolderName}/{folderName}/{MetadataFileName(folderName)}";

    public static string RelativeParentMetadataPath(string folderName) =>
        $"{RootFolderName}/{MetadataFileName(folderName)}";
}
