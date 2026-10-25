using StoneText.App.Workspace;

namespace StoneText.App.BookProcessing;

/// <summary>
/// Outcome of one fresh import: the conversion identity, its owned work tree, provenance, safe
/// naming inputs, and the spine-ordered chapters with inclusion state.
/// </summary>
public sealed class ImportResult
{
    public ImportResult(
        string conversionId,
        string originalFileName,
        string bookStem,
        string workRoot,
        IReadOnlyList<Chapter> chapters,
        string sourceSha256)
    {
        ConversionId = conversionId;
        OriginalFileName = originalFileName;
        BookStem = bookStem;
        WorkRoot = workRoot;
        Chapters = chapters;
        SourceSha256 = sourceSha256;
        Naming = new NamingPlan(bookStem, conversionId);
        ConversionTempPath = ConversionWorkspace.TempPath(workRoot);
        ChildEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TEMP"] = ConversionTempPath,
            ["TMP"] = ConversionTempPath,
            // BLAS/OpenMP threads before torch loads; inter-op is set in-process by the worker.
            ["OMP_NUM_THREADS"] = "4",
            ["MKL_NUM_THREADS"] = "4",
            ["OPENBLAS_NUM_THREADS"] = "4",
            // A portable install must never write bytecode caches into its own folder.
            ["PYTHONDONTWRITEBYTECODE"] = "1",
        };
    }

    /// <summary>Canonical lowercase UUID identifying this conversion.</summary>
    public string ConversionId { get; }

    /// <summary>Original source file name, kept as provenance; the stem never replaces it.</summary>
    public string OriginalFileName { get; }

    public string BookStem { get; }

    public string WorkRoot { get; }

    public NamingPlan Naming { get; }

    /// <summary>Conversion-owned temporary area that child processes must use for TEMP/TMP.</summary>
    public string ConversionTempPath { get; }

    public IReadOnlyDictionary<string, string> ChildEnvironment { get; }

    public IReadOnlyList<Chapter> Chapters { get; }

    /// <summary>
    /// Lowercase hex SHA-256 of the source EPUB bytes, computed during import. It is provenance
    /// for the checkpoint; the EPUB itself is not needed after the import.
    /// </summary>
    public string SourceSha256 { get; }
}
