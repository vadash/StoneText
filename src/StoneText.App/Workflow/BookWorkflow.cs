using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>
/// The application-facing book workflow seam used by the UI. One workflow serves one book at a
/// time: it imports a fresh EPUB into an owned work tree under the DATA root, holds the live
/// chapter inclusion state, runs the offline big-model analysis of the included chapters, and
/// owns the cast state: the ordered speaking roles, their manual voice assignments, the
/// reserved-voice rule, and the readiness gate over the current non-stale voice catalog.
/// Review edits operate on the live analysis: rename, explicit merge, and casting-preference
/// edits replace CurrentAnalysis with a new ranked result and never re-import or re-run the
/// worker.
/// Neither import nor analysis keeps persisted progress: an interrupted stage is a visible
/// failure, and a new attempt begins at import with a fresh conversion identity.
/// </summary>
public sealed class BookWorkflow
{
    // Merged rows keep the worker's three-sample cap, so merged and unmerged rows read the same.
    private const int MaxSamples = 3;

    private readonly ConversionWorkspace _workspace;
    private readonly Func<string> _newConversionId;
    private readonly AnalyzeRun _analyzeRun;
    private readonly IEdgeSpeechProvider? _edge;

    // Keyed by role key, so a rename or preference edit never orphans an assignment; entries of
    // merged-away members are simply never consulted again.
    private readonly Dictionary<string, CastAssignment> _assignments = new(StringComparer.Ordinal);

    public BookWorkflow(string dataRoot, IEdgeSpeechProvider edge)
        : this(dataRoot, () => Guid.NewGuid().ToString("D"), new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, edge)
    {
    }

    internal BookWorkflow(string dataRoot)
        : this(dataRoot, () => Guid.NewGuid().ToString("D"), new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, null)
    {
    }

    internal BookWorkflow(string dataRoot, Func<string> newConversionId)
        : this(dataRoot, newConversionId, new BookNlpAnalyzer(AppContext.BaseDirectory).Analyze, null)
    {
    }

    internal BookWorkflow(string dataRoot, Func<string> newConversionId, AnalyzeRun analyzeRun, IEdgeSpeechProvider? edge = null)
    {
        _workspace = new ConversionWorkspace(dataRoot);
        _newConversionId = newConversionId;
        _analyzeRun = analyzeRun;
        _edge = edge;
    }

    public ImportResult? CurrentImport { get; private set; }

    public AnalysisResult? CurrentAnalysis { get; private set; }

    /// <summary>
    /// The current voice catalog: the last successful retrieval, stale-marked by a failed refresh
    /// that had a success to keep. Null before the first success and after a fresh import.
    /// Staleness never establishes online availability.
    /// </summary>
    public EdgeCatalogResult? CurrentCatalog { get; private set; }

    /// <summary>
    /// True once this conversion's single analysis attempt has started. Success, failure, and
    /// cancellation all keep it true until the next Import resets it, so the UI can gate the
    /// Analyze command on the same truth the workflow enforces.
    /// </summary>
    public bool AnalysisAttempted => _workspace.AnalysisAttempted;

    /// <summary>True strictly between BeginAnalysisRun and the run's settle; the UI's Analyze/Cancel gates read it.</summary>
    public bool IsAnalysisInFlight => _workspace.IsAnalysisInFlight;

    /// <summary>Starts the single-flight analysis run owned by the workspace.</summary>
    internal ConversionWorkspace.AnalysisRunScope BeginAnalysisRun() => _workspace.BeginAnalysisRun();

    /// <summary>Graceful-first cancellation of the running analysis; a no-op when idle.</summary>
    public void CancelAnalysis() => _workspace.CancelAnalysis();

    /// <summary>Raised on the run-settling thread once a started analysis has fully settled.</summary>
    public event Action? AnalysisSettled
    {
        add => _workspace.AnalysisSettled += value;
        remove => _workspace.AnalysisSettled -= value;
    }

    public ImportResult Import(string epubPath)
    {
        if (!File.Exists(epubPath))
            throw new ImportFailedException($"EPUB file not found: {epubPath}");

        string originalFileName = Path.GetFileName(epubPath);
        string stem = SafeStem.FromFileName(originalFileName);
        string conversionId = _newConversionId();
        string workRoot = _workspace.CreateConversionTree(conversionId);

        // A failed extraction keeps the owned work tree: only this conversion's disposable work is
        // affected, and discarding owned work belongs to the later conversion-lifecycle tickets.
        IReadOnlyList<Chapter> chapters = EpubImporter.Import(epubPath, ConversionWorkspace.ExtractionDirectory(workRoot));
        var result = new ImportResult(conversionId, originalFileName, stem, workRoot, chapters);
        CurrentImport = result;
        // Analysis belongs to one conversion: a fresh import drops the previous result; the
        // workspace resets the attempt gate when the fresh work tree is created.
        CurrentAnalysis = null;
        // The cast belongs to one conversion too: choices, roles, and the held catalog reset
        // with the analysis state they were built from.
        CurrentCatalog = null;
        _assignments.Clear();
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
        _workspace.EnsureAttemptAllowed(import.ConversionId, CurrentAnalysis is not null);
        IReadOnlyList<Chapter> included = GetIncludedChapters();
        if (included.Count == 0)
        {
            _workspace.MarkAttempted();
            throw new AnalysisFailedException("Nothing to analyze: no chapter is included.", AnalysisFailureKind.WorkerReported);
        }

        _workspace.MarkAttempted();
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

    /// <summary>
    /// Refreshes the voice catalog through the provider; the same Catalog operation every time.
    /// On an outage the last success stays current and is stale-marked; with no prior success the
    /// failure is reported without a catalog.
    /// </summary>
    public CatalogRefreshResult RefreshCatalog(CancellationToken cancellation)
    {
        _ = _edge ?? throw new InvalidOperationException("No Edge provider is wired into the workflow for catalog refresh.");
        try
        {
            CurrentCatalog = _edge.Catalog(cancellation);
            return new CatalogRefreshResult(CatalogRefreshOutcome.Fresh, null);
        }
        catch (EdgeFailedException failure)
        {
            if (CurrentCatalog is null)
                return new CatalogRefreshResult(CatalogRefreshOutcome.Failed, failure.Message);
            CurrentCatalog = CurrentCatalog.AsStale();
            return new CatalogRefreshResult(CatalogRefreshOutcome.KeptStale, failure.Message);
        }
    }

    /// <summary>
    /// The ordered cast roles: the narrator, the one unknown speaker, then the ranked characters
    /// of the live analysis with their dialogue-passage counts and current casting preference.
    /// </summary>
    public IReadOnlyList<CastRole> CastRoles
    {
        get
        {
            var roles = new List<CastRole>
            {
                new(CastRoleKind.Narrator, null, "Narrator", 0, null),
                new(CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0, null),
            };
            if (CurrentAnalysis is not null)
            {
                roles.AddRange(CurrentAnalysis.Characters.Select(character => new CastRole(
                    CastRoleKind.Character, character.CharacterId, character.DisplayName,
                    character.PassageCount, character.Preference)));
            }
            return roles;
        }
    }

    /// <summary>The manual voice assignment held for the role, or null when the role is still empty.</summary>
    public CastAssignment? Assignment(CastRole role)
    {
        RequireRole(role);
        return AssignmentOrNull(role);
    }

    /// <summary>
    /// Whether the voice is a reserved voice of a role other than the given one: a user-chosen
    /// voice is unavailable to every other role.
    /// </summary>
    public bool IsVoiceReserved(VoiceReference voice, CastRole forRole)
    {
        IReadOnlyList<CastRole> roles = CastRoles;
        RequireRole(forRole, roles);
        return roles.Any(other => other.RoleKey != forRole.RoleKey
            && AssignmentOrNull(other)?.Voice == voice);
    }

    /// <summary>
    /// Records the manual voice assignment for one role. A voice reserved by another role is
    /// refused without any state change, and a role that is not a current cast role is refused.
    /// </summary>
    public void AssignVoice(CastRole role, VoiceReference voice)
    {
        RequireRole(role);
        if (IsVoiceReserved(voice, role))
            throw new ArgumentException(
                $"The voice {voice.Provider}/{voice.VoiceId} is a reserved voice of another role.", nameof(voice));
        _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
    }

    /// <summary>
    /// Forces an assignment past the reservation guard so readiness's independent conflict
    /// re-check stays observable; production callers always go through AssignVoice.
    /// </summary>
    internal void ForceAssignment(CastRole role, VoiceReference voice)
    {
        RequireRole(role);
        _assignments[role.RoleKey] = new CastAssignment(voice, VoiceProvenance.Manual);
    }

    /// <summary>
    /// The readiness gate over all roles: complete only when every role holds an assignment that
    /// is available in the current non-stale catalog and pairwise distinct. Problems name exactly
    /// the deficient roles, one each, in cast order; a conflict outranks an availability problem,
    /// because either way the role needs a new voice. Distinctness is re-checked here
    /// independently of the AssignVoice guard, so a stored duplicate can never read as ready.
    /// </summary>
    public CastReadiness Readiness
    {
        get
        {
            IReadOnlyList<CastRole> roles = CastRoles;
            bool availabilityVerified = CurrentCatalog is { IsStale: false };
            var problemByRole = new Dictionary<string, CastRoleProblem>();
            var assigned = new List<(CastRole Role, VoiceReference Voice)>();
            foreach (CastRole role in roles)
            {
                CastAssignment? assignment = AssignmentOrNull(role);
                if (assignment is null)
                    problemByRole[role.RoleKey] = new CastRoleProblem(
                        role, CastProblemKind.Unassigned, $"{role.DisplayName} has no voice chosen yet.");
                else
                    assigned.Add((role, assignment.Voice));
            }

            foreach (IGrouping<VoiceReference, (CastRole Role, VoiceReference Voice)> duplicate
                in assigned.GroupBy(entry => entry.Voice).Where(group => group.Count() > 1))
            {
                foreach (CastRole role in duplicate.Select(entry => entry.Role))
                {
                    string other = duplicate.First(entry => entry.Role.RoleKey != role.RoleKey).Role.DisplayName;
                    problemByRole[role.RoleKey] = new CastRoleProblem(
                        role, CastProblemKind.Conflict,
                        $"{duplicate.Key.VoiceId} is also the reserved voice of {other}.");
                }
            }

            foreach ((CastRole role, VoiceReference voice) in assigned)
            {
                if (problemByRole.ContainsKey(role.RoleKey))
                    continue;
                if (!availabilityVerified)
                {
                    problemByRole[role.RoleKey] = new CastRoleProblem(
                        role, CastProblemKind.AvailabilityUnverified,
                        $"{voice.VoiceId} could not be checked against a current voice catalog.");
                    continue;
                }
                VoiceCatalogRecord? record = CurrentCatalog!.Records
                    .FirstOrDefault(candidate => candidate.Reference == voice);
                if (record is null)
                {
                    problemByRole[role.RoleKey] = new CastRoleProblem(
                        role, CastProblemKind.VoiceUnavailable,
                        $"{voice.VoiceId} is no longer in the service catalog.");
                }
                else if (!record.Available)
                {
                    problemByRole[role.RoleKey] = new CastRoleProblem(
                        role, CastProblemKind.VoiceUnavailable,
                        record.ProblemReason ?? $"{voice.VoiceId} is not usable.");
                }
            }

            CastRoleProblem[] problems = roles
                .SelectMany(role => problemByRole.TryGetValue(role.RoleKey, out CastRoleProblem? problem)
                    ? [problem]
                    : Array.Empty<CastRoleProblem>())
                .ToArray();
            return new CastReadiness(problems.Length == 0, problems);
        }
    }

    private CastAssignment? AssignmentOrNull(CastRole role) =>
        _assignments.TryGetValue(role.RoleKey, out CastAssignment? assignment) ? assignment : null;

    private CastRole RequireRole(CastRole role, IReadOnlyList<CastRole>? roles = null) =>
        (roles ?? CastRoles).SingleOrDefault(candidate => candidate.RoleKey == role.RoleKey)
        ?? throw new ArgumentException($"Not a current cast role: {role.DisplayName}.");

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
