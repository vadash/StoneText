using StoneText.App.BookProcessing;

namespace StoneText.App.Workspace;

/// <summary>
/// The conversion workspace: the root every conversion's work tree lives under. One conversion
/// owns one work tree, created here and then owned by <see cref="ConversionWorkTree"/>.
/// </summary>
internal sealed class ConversionWorkspace
{
    private readonly string _dataRoot;

    public ConversionWorkspace(string dataRoot)
    {
        _dataRoot = dataRoot;
    }

    /// <summary>The folder holding every conversion's work tree; discovery scans it and refuses
    /// to delete anything outside one direct child of it.</summary>
    public string WorkParent => Path.Combine(_dataRoot, "work");

    /// <summary>The folder holding finished audiobooks: <c>&lt;DATA&gt;/books/</c>.</summary>
    public string BooksParent => BookOutput.BooksParent(_dataRoot);

    /// <summary>
    /// Creates the fresh work tree of one conversion and returns its owner. A pre-existing folder
    /// is refused with its contents untouched: a conversion identity must never adopt foreign
    /// work.
    /// </summary>
    public ConversionWorkTree CreateConversionTree(string conversionId)
    {
        string workRoot = Path.Combine(WorkParent, conversionId);
        if (Directory.Exists(workRoot))
            throw new ImportFailedException($"Conversion work folder already exists, refusing to overwrite: {workRoot}");

        try
        {
            Directory.CreateDirectory(workRoot);
            foreach (string area in ConversionWorkTree.Areas)
                Directory.CreateDirectory(Path.Combine(workRoot, area));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImportFailedException($"Could not create conversion work folders: {workRoot} ({ex.Message})");
        }

        return ConversionWorkTree.Open(workRoot);
    }
}
