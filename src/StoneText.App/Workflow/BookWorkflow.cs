using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.Workflow;

/// <summary>
/// The application-facing book workflow seam used by the UI. One workflow serves one book at a
/// time: it imports a fresh EPUB into an owned work tree under the DATA root, holds the live
/// chapter inclusion state, and runs the offline big-model analysis of the included chapters.
/// Neither import nor analysis keeps persisted progress: an interrupted stage is a visible
/// failure, and a new attempt begins at import with a fresh conversion identity.
/// </summary>
public sealed class BookWorkflow
{
    private static readonly string[] WorkAreas = ["analysis", "native", "tmp", "preview"];

    private readonly string _dataRoot;
    private readonly Func<string> _newConversionId;
    private readonly AnalyzeRun _analyzeRun;
    private bool _analysisAttempted;

    public BookWorkflow(string dataRoot)
        : this(dataRoot, () => Guid.NewGuid().ToString("D"), new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze)
    {
    }

    internal BookWorkflow(string dataRoot, Func<string> newConversionId)
        : this(dataRoot, newConversionId, new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze)
    {
    }

    internal BookWorkflow(string dataRoot, Func<string> newConversionId, AnalyzeRun analyzeRun)
    {
        _dataRoot = dataRoot;
        _newConversionId = newConversionId;
        _analyzeRun = analyzeRun;
    }

    public ImportResult? CurrentImport { get; private set; }

    public AnalysisResult? CurrentAnalysis { get; private set; }

    /// <summary>
    /// True once this conversion's single analysis attempt has started. Success, failure, and
    /// cancellation all keep it true until the next Import resets it, so the UI can gate the
    /// Analyze command on the same truth the workflow enforces.
    /// </summary>
    public bool AnalysisAttempted => _analysisAttempted;

    public ImportResult Import(string epubPath)
    {
        if (!File.Exists(epubPath))
            throw new ImportFailedException($"EPUB file not found: {epubPath}");

        string originalFileName = Path.GetFileName(epubPath);
        string stem = SafeStem.FromFileName(originalFileName);
        string conversionId = _newConversionId();
        string workRoot = Path.Combine(_dataRoot, "work", conversionId);
        if (Directory.Exists(workRoot))
            throw new ImportFailedException($"Conversion work folder already exists, refusing to overwrite: {workRoot}");

        try
        {
            Directory.CreateDirectory(workRoot);
            foreach (string area in WorkAreas)
                Directory.CreateDirectory(Path.Combine(workRoot, area));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImportFailedException($"Could not create conversion work folders: {workRoot} ({ex.Message})");
        }

        // A failed extraction keeps the owned work tree: only this conversion's disposable work is
        // affected, and discarding owned work belongs to the later conversion-lifecycle tickets.
        IReadOnlyList<Chapter> chapters = EpubImporter.Import(epubPath, Path.Combine(workRoot, "analysis", "epub"));
        var result = new ImportResult(conversionId, originalFileName, stem, workRoot, chapters);
        CurrentImport = result;
        // Analysis belongs to one conversion: a fresh import invalidates the previous analysis.
        CurrentAnalysis = null;
        _analysisAttempted = false;
        return result;
    }

    /// <summary>
    /// The prepared included-chapter text: included chapters in spine order with their exact text.
    /// Excluded chapters appear nowhere in this list.
    /// </summary>
    public IReadOnlyList<Chapter> GetIncludedChapters() =>
        CurrentImport?.Chapters.Where(chapter => chapter.Included).ToArray() ?? [];

    /// <summary>
    /// Analyzes the included chapters with the bundled offline big-model worker and returns the
    /// ranked review result. Exactly one bundled worker process runs, it has exited before this
    /// returns, and any failure — missing assets, protocol faults, worker exit, cancellation — is
    /// a visible AnalysisFailedException with no partial or persisted result. A new attempt after
    /// a failure restarts at import with a fresh conversion identity.
    /// </summary>
    public AnalysisResult Analyze(CancellationToken cancellationToken = default, IProgress<WorkerProtocol.AnalysisProgress>? progress = null)
    {
        ImportResult import = CurrentImport
            ?? throw new AnalysisFailedException("Nothing to analyze: import an EPUB first.", AnalysisFailureKind.WorkerReported);
        if (_analysisAttempted)
        {
            // The UI gates this state out before the click; this guard is the seam backstop and
            // must not call a completed analysis unclean.
            string outcome = CurrentAnalysis is null
                ? "did not complete cleanly"
                : "completed; its review stays until a fresh import";
            throw new AnalysisFailedException(
                $"Analysis already ran for conversion {import.ConversionId} and {outcome}; import again for a fresh conversion identity.",
                AnalysisFailureKind.WorkerReported);
        }
        IReadOnlyList<Chapter> included = GetIncludedChapters();
        if (included.Count == 0)
        {
            _analysisAttempted = true;
            throw new AnalysisFailedException("Nothing to analyze: no chapter is included.", AnalysisFailureKind.WorkerReported);
        }

        _analysisAttempted = true;
        AnalysisJob job = WorkerAssets.CreateJob(import, included);
        AnalysisResult result = _analyzeRun(job, cancellationToken, progress);
        CurrentAnalysis = result;
        return result;
    }
}

/// <summary>The analysis seam the workflow drives; the production run targets the bundled worker.</summary>
internal delegate AnalysisResult AnalyzeRun(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress);
