using StoneText.App.Analysis;
using StoneText.App.BookProcessing;

namespace StoneText.App.Workflow;

/// <summary>
/// The application-facing book workflow seam used by the UI. One workflow serves one book at a
/// time: it imports a fresh EPUB into an owned work tree under the DATA root, holds the live
/// chapter inclusion state, and runs the offline big-model analysis of the included chapters.
/// Review edits operate on the live analysis: rename, explicit merge, and casting-preference
/// edits replace CurrentAnalysis with a new ranked result and never re-import or re-run the
/// worker.
/// Neither import nor analysis keeps persisted progress: an interrupted stage is a visible
/// failure, and a new attempt begins at import with a fresh conversion identity.
/// </summary>
public sealed class BookWorkflow
{
    private static readonly string[] WorkAreas = ["analysis", "native", "tmp", "preview"];

    // Merged rows keep the worker's three-sample cap, so merged and unmerged rows read the same.
    private const int MaxSamples = 3;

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

    /// <summary>
    /// Renames one review character's display name. The stable identity, aliases, passage
    /// count, samples, and chapter spans stay unchanged, and the canonical ranking orders by
    /// identity, so a rename reorders nothing. An unknown id is refused and leaves the review
    /// state untouched; narrator and unknown-speaker roles are not review characters.
    /// </summary>
    public AnalysisResult RenameCharacter(string characterId, string displayName)
    {
        CharacterReview character = RequireCharacter(characterId);
        CurrentAnalysis = CurrentAnalysis!.WithCharacters(
            CurrentAnalysis.Characters.Select(row =>
                row.CharacterId == characterId ? character with { DisplayName = displayName } : row));
        return CurrentAnalysis;
    }

    /// <summary>
    /// Explicitly combines two or more review characters the user recognizes as one. The
    /// surviving identity is the smallest original identity; the merged row unites the aliases,
    /// sums the members' dialogue-passage counts (already-mapped passages are never recounted),
    /// keeps every source span, and records every original identity in OriginalIds so the later
    /// snapshot knows what was combined. Each original's raw pronoun evidence and explicit
    /// override stay recorded, so disagreeing suggestions and override collisions remain
    /// visible and one deliberate choice can still replace them. Member unions follow
    /// stable-identity order, so call order is irrelevant. Refusals (fewer than two distinct
    /// ids, or an id that is not a current review character) leave the review state untouched.
    /// </summary>
    public AnalysisResult MergeCharacters(params string[]? characterIds)
    {
        AnalysisResult analysis = CurrentAnalysis
            ?? throw new ArgumentException("Nothing to merge: analysis has not run for this conversion.", nameof(characterIds));
        var ids = new HashSet<string>(characterIds ?? []);
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);
        if (ids.Count < 2 || ids.Any(id => !rowsById.ContainsKey(id)))
            throw new ArgumentException(
                "A merge needs two or more distinct ids of current review characters; narrator and unknown-speaker roles are not review rows.",
                nameof(characterIds));

        CharacterReview[] members = ids
            .Select(id => rowsById[id])
            .OrderBy(AnalysisResult.IdentityRank)
            .ThenBy(row => row.CharacterId, StringComparer.Ordinal)
            .ToArray();
        CharacterReview survivor = members[0];
        var aliases = new List<string>();
        var originalIds = new List<string>();
        var spans = new List<SourceSpan>();
        // Original ids partition across members, so these per-id unions never collide.
        var pronouns = new Dictionary<string, IReadOnlyDictionary<string, int>>();
        var overrides = new Dictionary<string, CastingPreference>();
        foreach (CharacterReview member in members)
        {
            originalIds.AddRange(member.OriginalIds);
            aliases.AddRange(member.Aliases);
            spans.AddRange(member.Spans);
            foreach (string originalId in member.OriginalIds)
            {
                if (member.PronounsByOriginalId.TryGetValue(originalId, out IReadOnlyDictionary<string, int>? counts))
                    pronouns[originalId] = counts;
                if (member.Overrides.TryGetValue(originalId, out CastingPreference preference))
                    overrides[originalId] = preference;
            }
        }
        var merged = new CharacterReview(
            survivor.CharacterId,
            survivor.DisplayName,
            members.Sum(member => member.PassageCount),
            DistinctInOrder(aliases),
            members.SelectMany(member => member.Samples).Take(MaxSamples).ToArray(),
            spans,
            DistinctInOrder(originalIds),
            pronouns,
            overrides);
        CurrentAnalysis = analysis.WithCharacters(
            analysis.Characters.Where(row => !ids.Contains(row.CharacterId)).Append(merged));
        return CurrentAnalysis;
    }

    /// <summary>
    /// Records or clears one review row's explicit casting preference. Both are whole-row
    /// decisions: setting replaces every per-original override the row carries with one
    /// row-wide value, and clearing removes every active override, including member overrides
    /// inherited through a merge, so the retained evidence speaks again. Raw evidence and the
    /// suggestion it implies are never rewritten. Refusals leave the review state untouched.
    /// </summary>
    public AnalysisResult SetCastingPreference(string characterId, CastingPreference? preference)
    {
        CharacterReview character = RequireCharacter(characterId);
        var overrides = new Dictionary<string, CastingPreference>();
        if (preference is not null)
            overrides[characterId] = preference.Value;
        CurrentAnalysis = CurrentAnalysis!.WithCharacters(
            CurrentAnalysis.Characters.Select(row =>
                row.CharacterId == characterId ? character with { Overrides = overrides } : row));
        return CurrentAnalysis;
    }

    private CharacterReview RequireCharacter(string characterId)
    {
        AnalysisResult analysis = CurrentAnalysis
            ?? throw new ArgumentException("No review characters: analysis has not run for this conversion.", nameof(characterId));
        return analysis.Characters.SingleOrDefault(row => row.CharacterId == characterId)
            ?? throw new ArgumentException($"Not a current review character: {characterId}.");
    }

    private static string[] DistinctInOrder(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Where(value => seen.Add(value)).ToArray();
    }
}

/// <summary>The analysis seam the workflow drives; the production run targets the bundled worker.</summary>
internal delegate AnalysisResult AnalyzeRun(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress);
