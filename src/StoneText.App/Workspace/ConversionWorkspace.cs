using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.Workspace;

/// <summary>
/// The conversion workspace: the single home of the book project's work-tree layout and of the
/// analysis and conversion run gates. One conversion owns one work tree under the DATA root with
/// exactly four areas, every consumer asks this module for a work-tree path instead of
/// recomputing one, and the single-attempt analysis rule, the single-flight run scopes, and the
/// fresh-import invalidation are each stated here once.
/// </summary>
internal sealed class ConversionWorkspace
{
    private readonly string _dataRoot;
    private bool _attempted;
    private AnalysisRunScope? _activeRun;
    private ConversionRunScope? _activeConversionRun;

    public ConversionWorkspace(string dataRoot)
    {
        _dataRoot = dataRoot;
    }

    /// <summary>The folder holding every conversion's work tree; discovery scans it and refuses
    /// to delete anything outside one direct child of it.</summary>
    public string WorkParent => Path.Combine(_dataRoot, "work");

    /// <summary>The folder holding finished audiobooks: <c>&lt;DATA&gt;/books/</c>.</summary>
    public string BooksParent => BookOutput.BooksParent(_dataRoot);

    /// <summary>Raised on the disposing thread once a started analysis run has fully settled.</summary>
    public event Action? AnalysisSettled;

    /// <summary>The four areas every conversion work tree contains.</summary>
    internal static readonly IReadOnlyList<string> WorkAreas = ["analysis", "native", "tmp", "preview"];

    /// <summary>Child processes must run with TEMP/TMP inside the conversion's tmp area.</summary>
    internal static string TempPath(string workRoot) => Path.Combine(workRoot, "tmp");

    /// <summary>Where the imported EPUB is extracted for the rest of the conversion.</summary>
    internal static string ExtractionDirectory(string workRoot) => Path.Combine(workRoot, "analysis", "epub");

    /// <summary>The analysis files of one conversion: worker input, output, and result.</summary>
    internal static AnalysisLocations AnalysisPaths(string workRoot)
    {
        string analysisArea = Path.Combine(workRoot, "analysis");
        return new AnalysisLocations(
            InputFile: Path.Combine(analysisArea, "input.json"),
            OutputDirectory: Path.Combine(analysisArea, "output"),
            ResultFile: Path.Combine(analysisArea, "result.json"));
    }

    /// <summary>
    /// The preview file for one generation of one voice. The generation in the name keeps
    /// concurrent preview runs from sharing one file.
    /// </summary>
    internal static string PreviewFilePath(string workRoot, int generation, string voiceId) =>
        Path.Combine(workRoot, "preview", $"preview-{generation}-{voiceId}.mp3");

    /// <summary>The immutable conversion checkpoint: the one file that freezes the book.</summary>
    internal static string SnapshotPath(string workRoot) => Path.Combine(workRoot, "snapshot.json");

    /// <summary>The unfinished-conversion record: the committed chunks plus the failure, if any.</summary>
    internal static string RecoveryPath(string workRoot) => Path.Combine(workRoot, "recovery.json");

    /// <summary>Where committed native audio and its per-chunk records live.</summary>
    internal static string NativeDirectory(string workRoot) => Path.Combine(workRoot, "native");

    internal static string NativeAudioPath(string workRoot, string chunkId) =>
        Path.Combine(NativeDirectory(workRoot), chunkId + ".mp3");

    internal static string NativeRecordPath(string workRoot, string chunkId) =>
        Path.Combine(NativeDirectory(workRoot), chunkId + ".json");

    /// <summary>
    /// Creates the fresh work tree of one conversion and returns its root. A pre-existing folder
    /// is refused with its contents untouched: a conversion identity must never adopt foreign
    /// work. Creation also resets the analysis state, the single statement of fresh-import
    /// invalidation.
    /// </summary>
    public string CreateConversionTree(string conversionId)
    {
        string workRoot = Path.Combine(WorkParent, conversionId);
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

        _attempted = false;
        return workRoot;
    }

    /// <summary>
    /// True once this conversion's single analysis attempt has started. Success, failure, and
    /// cancellation all keep it true until the next conversion tree is created, so the UI can
    /// gate the Analyze command on the same truth the workflow enforces.
    /// </summary>
    public bool AnalysisAttempted => _attempted;

    /// <summary>
    /// The single-attempt backstop for the Analyze seam. The UI gates this state out before the
    /// click; this guard must not call a completed analysis unclean, so the message branches on
    /// whether the attempt left a committed result.
    /// </summary>
    public void EnsureAttemptAllowed(string conversionId, bool hasCommittedResult)
    {
        if (!_attempted)
            return;
        string outcome = hasCommittedResult
            ? "completed; its review stays until a fresh import"
            : "did not complete cleanly";
        throw new AnalysisFailedException(
            $"Analysis already ran for conversion {conversionId} and {outcome}; import again for a fresh conversion identity.",
            AnalysisFailureKind.WorkerReported);
    }

    /// <summary>Marks the conversion's one analysis attempt as started; idempotent.</summary>
    public void MarkAttempted() => _attempted = true;

    /// <summary>
    /// Starts the single-flight analysis run. Exactly one run may be active at a time; a second
    /// Begin while one is in flight is a caller bug and throws.
    /// </summary>
    public AnalysisRunScope BeginAnalysisRun()
    {
        if (_activeRun is not null)
            throw new InvalidOperationException("An analysis run is already active; one analysis may run at a time.");
        var run = new AnalysisRunScope(this);
        _activeRun = run;
        return run;
    }

    /// <summary>True strictly between BeginAnalysisRun and the run's Dispose.</summary>
    public bool IsAnalysisInFlight => _activeRun is not null;

    /// <summary>Graceful-first cancellation of the active run; a no-op when idle.</summary>
    public void CancelAnalysis() => _activeRun?.Cancel();

    private void EndRun(AnalysisRunScope run)
    {
        _activeRun = null;
        AnalysisSettled?.Invoke();
    }

    /// <summary>Raised on the settling thread once a started conversion run has fully settled.</summary>
    public event Action? ConversionSettled;

    /// <summary>
    /// Starts the single-flight conversion run. Exactly one run may be active at a time; a second
    /// Begin while one is in flight is a caller bug and throws.
    /// </summary>
    public ConversionRunScope BeginConversionRun()
    {
        if (_activeConversionRun is not null)
            throw new InvalidOperationException("A conversion run is already active; one conversion may run at a time.");
        var run = new ConversionRunScope(this);
        _activeConversionRun = run;
        return run;
    }

    /// <summary>True strictly between BeginConversionRun and the run's Dispose.</summary>
    public bool IsConversionInFlight => _activeConversionRun is not null;

    /// <summary>Graceful-first cancellation of the active conversion run; a no-op when idle.</summary>
    public void CancelConversion() => _activeConversionRun?.Cancel();

    private void EndConversionRun(ConversionRunScope run)
    {
        _activeConversionRun = null;
        ConversionSettled?.Invoke();
    }

    /// <summary>
    /// One active analysis run: a scope-owned cancellation source plus the exactly-once settle
    /// handshake. Dispose ends the run once, deactivates it, and raises AnalysisSettled.
    /// </summary>
    public sealed class AnalysisRunScope : IDisposable
    {
        private readonly ConversionWorkspace _workspace;
        private readonly CancellationTokenSource _cancellation = new();
        private bool _disposed;

        internal AnalysisRunScope(ConversionWorkspace workspace)
        {
            _workspace = workspace;
        }

        public CancellationToken Token => _cancellation.Token;

        public bool IsCancellationRequested => _cancellation.IsCancellationRequested;

        public void Cancel() => _cancellation.Cancel();

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _workspace.EndRun(this);
            _cancellation.Dispose();
        }
    }

    /// <summary>The analysis file locations inside one conversion's work tree.</summary>
    internal sealed record AnalysisLocations(string InputFile, string OutputDirectory, string ResultFile);

    /// <summary>
    /// One active conversion run: a scope-owned cancellation source plus the exactly-once settle
    /// handshake. Dispose ends the run once, deactivates it, and raises ConversionSettled.
    /// </summary>
    public sealed class ConversionRunScope : IDisposable
    {
        private readonly ConversionWorkspace _workspace;
        private readonly CancellationTokenSource _cancellation = new();
        private bool _disposed;

        internal ConversionRunScope(ConversionWorkspace workspace)
        {
            _workspace = workspace;
        }

        public CancellationToken Token => _cancellation.Token;

        public bool IsCancellationRequested => _cancellation.IsCancellationRequested;

        public void Cancel() => _cancellation.Cancel();

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _workspace.EndConversionRun(this);
            _cancellation.Dispose();
        }
    }
}
