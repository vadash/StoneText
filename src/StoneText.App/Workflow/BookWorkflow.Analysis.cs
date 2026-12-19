using System.Diagnostics;
using System.Security.Cryptography;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>Import, analysis, review edits, and the voice catalog the rest of the workflow reads.</summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Reads every held provider's catalog, each provider on its own. A provider that declared
    /// itself unavailable at startup is never asked: it contributes no records, and its declared
    /// reason becomes a problem line. A provider whose read fails contributes a problem line and
    /// keeps only its own previous rows and revision, while every other provider's fresh rows
    /// land. The merge publishes the held providers' concatenation in registry order. A read in
    /// which no provider succeeded and no unavailable provider had rows to drop changes nothing,
    /// so the held catalog instance stays the one the cast is judged by. The problems are the
    /// lines the screen shows, already naming their provider; an empty list means every held
    /// provider's catalog arrived.
    /// </summary>
    private CatalogRead RefreshCatalogCore(CancellationToken cancellation)
    {
        if (_providers.Providers.Count == 0)
            throw new InvalidOperationException("No speech provider is wired into the workflow for catalog refresh.");

        // Provider I/O never holds the state gate. Each provider's description comes from the
        // registry's captured copy, which is the one answer to availability and the provider id,
        // so the loop never asks a provider to describe itself again.
        var outcomes = new List<ProviderRead>(_providers.Providers.Count);
        var problems = new List<string>();
        for (int index = 0; index < _providers.Providers.Count; index++)
        {
            ITtsProvider provider = _providers.Providers[index];
            TtsProviderDescription description = _providers.Descriptions[index];
            if (!description.Available)
            {
                problems.Add($"{description.ProviderId}: {description.AvailabilityReason ?? "the provider cannot run"}");
                outcomes.Add(new ProviderRead(description.ProviderId, Fresh: null, KeepPreviousRows: false));
                continue;
            }
            try
            {
                outcomes.Add(new ProviderRead(description.ProviderId, provider.Catalog(cancellation), KeepPreviousRows: false));
            }
            catch (TtsFailedException failure)
            {
                Log.Warning(
                    failure,
                    "Voice catalog refresh failed for {Provider}: {Reason}",
                    description.ProviderId,
                    failure.Message);
                problems.Add($"{description.ProviderId}: {failure.Message}");
                outcomes.Add(new ProviderRead(description.ProviderId, Fresh: null, KeepPreviousRows: true));
            }
        }
        CatalogRead read = _state.Update(facts => MergeCatalog(facts, outcomes, problems));
        // Only a read that landed at least one provider's fresh rows may replace the cache: a
        // complete outage must leave the last known catalog for the next launch.
        if (read.Catalog is not null && read.SucceededProviders.Count > 0)
            CatalogCache.Save(DataRoot, read.Catalog, read.ProviderRevisions);
        return read;
    }

    /// <summary>
    /// One held provider's part in a catalog refresh. <see cref="Fresh"/> holds the catalog this
    /// read returned, or null when the provider contributed nothing new.
    /// <see cref="KeepPreviousRows"/> is true only for a provider whose read failed, which keeps
    /// exactly its previous rows and revision in the merge. <see cref="ProviderId"/> names the
    /// provider in the problem lines and selects its previous rows; it comes from the registry's
    /// captured description, so the provider is never asked to describe itself again.
    /// </summary>
    private sealed record ProviderRead(string ProviderId, TtsCatalogResult? Fresh, bool KeepPreviousRows);

    /// <summary>
    /// The one merge the refresh commits, in registry order: a fresh provider's rows replace its
    /// previous rows, a failed provider keeps exactly its previous rows and its previous revision,
    /// and an unavailable provider contributes nothing, so its previous rows are dropped. When no
    /// provider is fresh and no unavailable provider had rows to drop, nothing changes: the held
    /// catalog and revisions stay exactly as they were, and the caller receives that same catalog
    /// instance. Otherwise the catalog is rebuilt, its source revision is the distinct non-empty
    /// per-provider revisions joined in registry order, and its retrieval time is the latest of
    /// this read's fresh reads and any previous catalog whose rows were retained.
    /// </summary>
    private static CatalogRead MergeCatalog(BookFacts facts, IReadOnlyList<ProviderRead> outcomes, IReadOnlyList<string> problems)
    {
        bool anyFresh = outcomes.Any(outcome => outcome.Fresh is not null);
        bool dropsPreviousRows = !anyFresh && outcomes.Any(outcome =>
            !outcome.KeepPreviousRows
            && facts.Catalog is not null
            && facts.Catalog.Records.Any(record => record.Reference.Provider == outcome.ProviderId));
        if (!anyFresh && !dropsPreviousRows)
        {
            return new CatalogRead(
                facts.Catalog,
                problems,
                [],
                new Dictionary<string, string>(facts.CatalogRevisions, StringComparer.Ordinal));
        }

        var records = new List<VoiceCatalogRecord>();
        var revisions = new List<string>();
        var byProvider = new Dictionary<string, string>(StringComparer.Ordinal);
        var succeeded = new List<string>();
        DateTimeOffset retrievedAt = DateTimeOffset.MinValue;
        foreach (ProviderRead outcome in outcomes)
        {
            if (outcome.Fresh is { } fresh)
            {
                records.AddRange(fresh.Records);
                succeeded.Add(outcome.ProviderId);
                AddRevision(outcome.ProviderId, fresh.SourceRevision, revisions, byProvider);
                if (fresh.RetrievedAt > retrievedAt)
                    retrievedAt = fresh.RetrievedAt;
                continue;
            }
            if (!outcome.KeepPreviousRows || facts.Catalog is null)
                continue;
            if (facts.CatalogRevisions.TryGetValue(outcome.ProviderId, out string? revision))
                AddRevision(outcome.ProviderId, revision, revisions, byProvider);
            int retained = records.Count;
            records.AddRange(facts.Catalog.Records.Where(record => record.Reference.Provider == outcome.ProviderId));
            if (records.Count > retained && facts.Catalog.RetrievedAt > retrievedAt)
                retrievedAt = facts.Catalog.RetrievedAt;
        }
        var merged = new TtsCatalogResult(records, string.Join("+", revisions), retrievedAt);
        facts.Catalog = merged;
        facts.CatalogRevisions.Clear();
        foreach ((string providerId, string revision) in byProvider)
            facts.CatalogRevisions[providerId] = revision;
        return new CatalogRead(
            merged,
            problems,
            succeeded,
            new Dictionary<string, string>(byProvider, StringComparer.Ordinal));
    }

    private static void AddRevision(
        string providerId, string revision, List<string> revisions, Dictionary<string, string> byProvider)
    {
        if (revision.Length == 0)
            return;
        if (!revisions.Contains(revision, StringComparer.Ordinal))
            revisions.Add(revision);
        byProvider[providerId] = revision;
    }

    /// <summary>
    /// The catalog revision each held provider's last successful refresh reported, keyed by
    /// provider id. A provider whose catalog is unknown is simply absent, so the identity capture
    /// records it as unpublished rather than borrowing another provider's revision.
    /// </summary>
    private Dictionary<string, string> CatalogRevisions() => _state.ReadCatalogRevisions();

    /// <summary>
    /// The synthesis identity a resumed run must hold, rebuilt from the frozen snapshot. Each
    /// section keeps its own provider's current usable concurrency and dispatch group, because
    /// both are scheduling only and a resume may use different widths or a different group than
    /// the first attempt; the requested width stands in for a provider the registry no longer
    /// holds, and the frozen device mode decides its group.
    /// </summary>
    private SynthesisIdentity SnapshotIdentity(ConversionSnapshot snapshot) =>
        new(
            [.. snapshot.Synthesis.Providers.Select(section =>
            {
                TtsProviderDescription? description = _providers.Description(section.ProviderId);
                return new SynthesisProviderIdentity(
                    section.ProviderId,
                    section.ChunkLimitCharacters,
                    section.NativeFormat,
                    section.Device,
                    section.PackageRevision,
                    section.RuntimeRevision,
                    description?.UsableConcurrency ?? _requestedConcurrency,
                    description is not null
                        ? SynthesisGroups.Of(description)
                        : SynthesisGroups.OfDevice(section.Device));
            })], snapshot.Synthesis.PronunciationLexiconSha256 ?? "");

    public ImportResult Import(string epubPath)
    {
        _state.RequireUnlocked("Import");
        string originalFileName = Path.GetFileName(epubPath);
        var elapsed = Stopwatch.StartNew();
        try
        {
            if (!File.Exists(epubPath))
                throw new ImportFailedException($"EPUB file not found: {epubPath}");
            Log.Information(
                "Import {BookEvent}: reading {Path} ({FileName}).",
                "import-start",
                epubPath,
                originalFileName);
            string stem = SafeStem.FromFileName(originalFileName);
            string conversionId = _newConversionId();
            ConversionWorkTree tree = _workspace.CreateConversionTree(conversionId);

            // A failed conversion keeps the owned work tree. Calibre is the only processor; no
            // extraction or XML fallback can turn a converter failure into a successful import.
            CalibreImportResult converted;
            try
            {
                converted = _createImporter().Import(epubPath, tree.AnalysisDirectory, CancellationToken.None);
            }
            catch (CalibreUnavailableException failure)
            {
                throw new ImportFailedException($"Calibre is unavailable: {failure.Message}");
            }
            catch (CalibreImportException failure)
            {
                string diagnostics = string.IsNullOrWhiteSpace(failure.Diagnostics)
                    ? ""
                    : " " + failure.Diagnostics;
                throw new ImportFailedException($"Calibre conversion failed: {failure.Message}.{diagnostics}");
            }
            catch (OperationCanceledException failure)
            {
                throw new ImportFailedException($"EPUB import was cancelled: {failure.Message}");
            }
            catch (Exception failure)
            {
                throw new ImportFailedException($"EPUB import failed: {failure.Message}");
            }
            IReadOnlyList<Chapter> chapters = converted.Chapters
                .Select(chapter => new Chapter(
                    chapter.SpineIndex,
                    chapter.Text,
                    chapter.Title,
                    Chapter.DefaultIncluded(chapter.Title, chapter.Text, chapter.Linear, chapter.LandmarkTypes)))
                .ToArray();
            string sourceSha256 = AtomicFile.Sha256HexOfFile(epubPath);
            var result = new ImportResult(
                conversionId,
                originalFileName,
                stem,
                tree,
                chapters,
                sourceSha256,
                bookTitle: converted.BookTitle,
                author: converted.Author,
                language: converted.Language,
                publisher: converted.Publisher,
                coverBytes: converted.CoverBytes,
                coverMediaType: converted.CoverMediaType,
                coverImagePath: converted.CoverImagePath);
            // Analysis belongs to one conversion: a fresh import drops the previous result and reopens
            // the single analysis attempt in the same write.
            // The cast belongs to one conversion too: choices and the automatic-casting notes reset
            // with the analysis state they were built from, and the remembered static voices pre-fill
            // the four ever-present roles from the settings file, so a dropped book shows the mains
            // before any analysis runs; the successful analysis re-applies them over the kept manual
            // choices. The voice catalog does not reset: it describes the providers, not the book,
            // and dropping it would empty the picker until a refresh.
            _state.Update(facts =>
            {
                facts.Import = result;
                facts.Analysis = null;
                facts.AnalysisAttempted = false;
                facts.CarryOver = null;
                facts.CarriedCast = null;
                facts.CarryOverReview = null;
                facts.Assignments.Clear();
                facts.CastingNotes.Clear();
                facts.RestoredCharacters = [];
                facts.AccentSelection = new AccentSelection(true, true, false);
                facts.CastRound = 0;
                facts.ConversionStatus = IdleStatus();
                IReadOnlyDictionary<string, CastAssignment> prefilled = CastReset.ApplyRemembered(
                    new Dictionary<string, CastAssignment>(StringComparer.Ordinal),
                    CastRolesCore(facts, facts.Analysis),
                    _rememberedVoices(), facts.Catalog, _providers);
                foreach ((string roleKey, CastAssignment assignment) in prefilled)
                    facts.Assignments[roleKey] = assignment;
            });
            Log.Information(
                "Import {BookEvent}: {ConversionId} ({BookStem}) from {Path} ({FileName}) in {ElapsedMs} ms, "
                + "{Chapters} chapters ({IncludedChapters} included), sha {SourceSha256}.",
                "import-complete",
                result.ConversionId,
                result.BookStem,
                epubPath,
                originalFileName,
                elapsed.ElapsedMilliseconds,
                result.Chapters.Count,
                result.Chapters.Count(chapter => chapter.Included),
                result.SourceSha256);
            return result;
        }
        catch (ImportFailedException failure)
        {
            Log.Error(
                failure,
                "Import {BookEvent}: {Path} ({FileName}) failed.",
                "import-refused",
                epubPath,
                originalFileName);
            throw;
        }
    }

    /// <summary>
    /// Analyzes the included chapters with the bundled offline big-model worker and returns the
    /// ranked review result. Exactly one bundled worker process runs, it has exited before this
    /// returns, and any failure — missing assets, protocol faults, worker exit, cancellation — is
    /// a visible AnalysisFailedException with no partial or persisted result. A new attempt after
    /// a failure restarts at import with a fresh conversion identity. A successful analysis resets
    /// the cast in the same write that publishes the new roles: every automatic assignment is
    /// cleared, a manual assignment survives while the character it names survives, and the cast
    /// lands at round 0. A failed analysis changes nothing, because the clear comes after the run
    /// and never runs when the run throws.
    /// </summary>
    public AnalysisResult Analyze(
        IProgress<WorkerProtocol.AnalysisProgress>? progress = null,
        Action<int>? workerStarted = null,
        CancellationToken cancellationToken = default)
    {
        _state.RequireUnlocked("Analysis");
        bool started = false;
        string conversionId = "";
        try
        {
            BookSnapshot book = ReadSnapshot();
            ImportResult import = book.Import
                ?? throw new AnalysisFailedException("Nothing to analyze: import an EPUB first.", AnalysisFailureKind.WorkerReported);
            conversionId = import.ConversionId;
            _state.ClaimAnalysisAttempt(import.ConversionId, book.Analysis is not null);
            IReadOnlyList<Chapter> included = import.IncludedChapters;
            if (included.Count == 0)
                throw new AnalysisFailedException("Nothing to analyze: no chapter is included.", AnalysisFailureKind.WorkerReported);

            started = true;
            return RunAnalysis(import, included, "local", () =>
            {
                AnalysisJob job = WorkerAssets.CreateJob(import, included);
                return _analyzeRun(job, cancellationToken, progress, workerStarted);
            });
        }
        catch (AnalysisFailedException failure) when (failure.Kind != AnalysisFailureKind.Cancelled)
        {
            LogAnalysisFailure(failure, "local", conversionId, started);
            throw;
        }
    }

    /// <summary>
    /// Analyzes the included chapters through a supplied online runner and commits the result
    /// through the same write the offline path commits. The gate, the cast reset, and the
    /// review shape are identical; only the run itself differs.
    /// </summary>
    public AnalysisResult AnalyzeOnline(
        OnlineAnalysisRunner runner,
        OnlineAnalysisOptions options,
        IProgress<WorkerProtocol.AnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(options);
        _state.RequireUnlocked("Analysis");
        bool started = false;
        string conversionId = "";
        try
        {
            BookSnapshot book = ReadSnapshot();
            ImportResult import = book.Import
                ?? throw new AnalysisFailedException("Nothing to analyze: import an EPUB first.", AnalysisFailureKind.WorkerReported);
            conversionId = import.ConversionId;
            _state.ClaimAnalysisAttempt(import.ConversionId, book.Analysis is not null);
            IReadOnlyList<Chapter> included = import.IncludedChapters;
            if (included.Count == 0)
                throw new AnalysisFailedException("Nothing to analyze: no chapter is included.", AnalysisFailureKind.WorkerReported);
            if (OnlineEntry.Load(options.AppDirectory).Count == 0)
                throw new AnalysisFailedException(
                    "Online analysis needs one LLM entry in " + Path.Combine(options.AppDirectory, OnlineEntry.FileName) + ".",
                    AnalysisFailureKind.WorkerReported);

            started = true;
            return RunAnalysis(
                import,
                included,
                "online",
                () => runner.AnalyzeAsync(included, options, progress, cancellationToken).GetAwaiter().GetResult());
        }
        catch (AnalysisFailedException failure) when (failure.Kind != AnalysisFailureKind.Cancelled)
        {
            LogAnalysisFailure(failure, "online", conversionId, started);
            throw;
        }
    }

    private AnalysisResult RunAnalysis(
        ImportResult import,
        IReadOnlyList<Chapter> included,
        string source,
        Func<AnalysisResult> run)
    {
        Log.Information(
            "Analysis {BookEvent}: {Source} analysis of {ConversionId} over {IncludedChapters} included chapters.",
            "analysis-start",
            source,
            import.ConversionId,
            included.Count);
        var elapsed = Stopwatch.StartNew();
        AnalysisResult result = CommitResult(import, run());
        Log.Information(
            "Analysis {BookEvent}: {Source} {ConversionId} in {ElapsedMs} ms, {Characters} characters, {Passages} passages.",
            "analysis-complete",
            source,
            import.ConversionId,
            elapsed.ElapsedMilliseconds,
            result.Characters.Count,
            result.Characters.Sum(character => character.PassageCount));
        return result;
    }

    private static void LogAnalysisFailure(
        AnalysisFailedException failure, string source, string conversionId, bool started)
    {
        if (started)
        {
            Log.Error(
                failure,
                "Analysis {BookEvent}: {Source} analysis of {ConversionId} failed.",
                "analysis-failed",
                source,
                conversionId);
            return;
        }
        // A guard refusal is the user's own state, not an unexpected failure.
        Log.Warning(
            failure,
            "Analysis {BookEvent}: {Source} analysis of {ConversionId} was refused before it started.",
            "analysis-refused",
            source,
            conversionId);
    }

    private AnalysisResult CommitResult(ImportResult import, AnalysisResult result)
    {
        // The checkpoint lands before the state publishes the result, so a failed write cannot
        // leave a committed analysis with no durable copy beside it.
        AnalysisCheckpointStore.Save(import.Tree, result);
        CarryOverReview? reviewed = null;
        string? sourceFileName = null;
        // The roles and the assignments they are keyed against publish together: the analysis
        // result and the previous book voices are never visible at the same time. The cast lands
        // at round 0 with the automatic choices dropped and the manual choices for surviving
        // roles kept, in the same write that publishes the new roles.
        _state.Update(facts =>
        {
            facts.Analysis = result;
            IReadOnlyList<CastRole> roles = CastRolesCore(facts, result);
            IReadOnlyDictionary<string, CastAssignment> kept =
                CastReset.AfterAnalysis(facts.Assignments, roles);
            IReadOnlyDictionary<string, CastAssignment> assignments =
                CastReset.ApplyRemembered(kept, roles, _rememberedVoices(), facts.Catalog, _providers);
            facts.Assignments.Clear();
            foreach ((string roleKey, CastAssignment assignment) in assignments)
                facts.Assignments[roleKey] = assignment;
            facts.CastingNotes.Clear();
            facts.CastRound = 0;
            facts.CarriedCast = null;
            if (facts.CarryOver is { } source)
            {
                sourceFileName = source.FileName;
                reviewed = CarryOverReviewBuilder.Build(
                    result, source, ReadCastCore(facts), _excludedVoices(), _providers);
                facts.CarryOverReview = reviewed;
            }
            else
            {
                facts.CarryOverReview = null;
            }
        });
        PersistCarryOver();
        if (reviewed is not null)
        {
            Log.Information(
                "Carry over {BookEvent}: {SourceFileName} reviewed {Certain} certain, {Uncertain} uncertain, {MinorHidden} minor hidden.",
                "carry-over-reviewed",
                sourceFileName!,
                reviewed.CertainCount,
                reviewed.UncertainCount,
                reviewed.MinorHiddenCount);
        }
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
        _state.RequireUnlocked("Renaming a character");
        bool analysisRan = false;
        try
        {
            string beforeName = "";
            AnalysisResult updated = _state.Update(facts =>
            {
                analysisRan = facts.Analysis is not null;
                CharacterReview character = RequireCharacter(facts, characterId);
                beforeName = character.DisplayName;
                AnalysisResult renamed = facts.Analysis!.WithCharacters(
                    facts.Analysis.Characters.Select(row =>
                        row.CharacterId == characterId ? character with { DisplayName = displayName } : row));
                facts.Analysis = renamed;
                MarkCarryOverStale(facts, [characterId]);
                return renamed;
            });
            PersistCarryOver();
            Log.Information(
                "Review {BookEvent}: {CharacterId} renamed {BeforeName} to {AfterName}; {Characters} characters remain.",
                "review-rename",
                characterId,
                beforeName,
                displayName,
                updated.Characters.Count);
            return updated;
        }
        catch (ArgumentException refusal)
        {
            if (analysisRan)
            {
                Log.Warning(
                    refusal,
                    "Review {BookEvent} refused: {CharacterId} is not a review character.",
                    "review-rename-refused",
                    characterId);
            }
            else
            {
                Log.Warning(
                    refusal,
                    "Review {BookEvent} refused: analysis has not run for this conversion.",
                    "review-rename-refused");
            }
            throw;
        }
    }

    /// <summary>
    /// Explicitly combines two or more review characters the user recognizes as one. The
    /// surviving identity is the smallest original identity; the merged row unites the aliases,
    /// sums the members' dialogue-passage counts (already-mapped passages are never recounted),
    /// keeps every source span, and records every original identity in OriginalIds so the later
    /// snapshot knows what was combined. Each original's raw pronoun evidence, gender tag, and
    /// explicit override stay recorded, so disagreeing suggestions and override collisions remain
    /// visible and one deliberate choice can still replace them. Member unions follow
    /// stable-identity order, so call order is irrelevant. When the surviving row holds neither
    /// an assignment nor an applied carried row, the merged-away member with the most dialogue
    /// passages donates its assignment and its applied carried row, and a manual choice outranks
    /// an automatic one on equal counts. The transfer never reruns matching and never rewrites
    /// another role's assignment. Refusals (fewer than two distinct ids, or an id that is not a
    /// current review character) leave the review state untouched.
    /// </summary>
    public AnalysisResult MergeCharacters(params string[]? characterIds)
    {
        _state.RequireUnlocked("Merging characters");
        string mergedIds = string.Join(",", characterIds ?? []);
        bool analysisRan = false;
        try
        {
            AnalysisResult updated = _state.Update(facts =>
            {
                analysisRan = facts.Analysis is not null;
                return MergeCharactersCore(facts, characterIds);
            });
            PersistCarryOver();
            Log.Information(
                "Review {BookEvent}: merged {MergedIds}; {Characters} characters remain.",
                "review-merge",
                mergedIds,
                updated.Characters.Count);
            return updated;
        }
        catch (ArgumentException refusal)
        {
            if (analysisRan)
            {
                Log.Warning(
                    refusal,
                    "Review {BookEvent} refused: {MergedIds} is not a pair of current review characters.",
                    "review-merge-refused",
                    mergedIds);
            }
            else
            {
                Log.Warning(
                    refusal,
                    "Review {BookEvent} refused: analysis has not run for this conversion.",
                    "review-merge-refused");
            }
            throw;
        }
    }

    private static AnalysisResult MergeCharactersCore(BookFacts facts, string[]? characterIds)
    {
        AnalysisResult analysis = facts.Analysis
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
        var genderTags = new Dictionary<string, string>();
        var ageTags = new Dictionary<string, string>();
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
                if (member.GenderTagByOriginalId.TryGetValue(originalId, out string? genderTag))
                    genderTags[originalId] = genderTag;
                if (member.AgeTagsByOriginalId is { } memberAgeTags
                    && memberAgeTags.TryGetValue(originalId, out string? ageTag))
                    ageTags[originalId] = ageTag;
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
            genderTags,
            overrides,
            ageTags);
        AnalysisResult updated = analysis.WithCharacters(
            analysis.Characters.Where(row => !ids.Contains(row.CharacterId)).Append(merged));
        facts.Analysis = updated;
        ReconcileCastAfterMerge(facts, merged, members);
        MarkCarryOverStale(facts, ids);
        return updated;
    }

    /// <summary>
    /// Reconciles the cast for a merge just published. When the surviving row holds neither an
    /// assignment nor an applied carried row, the merged-away member that holds either donates
    /// one: ranks are the dialogue-passage count descending, a manual choice before an automatic
    /// one, the stable identity, then the ordinal id. The donor's assignment moves to the
    /// survivor key with the survivor's note cleared, and an applied donor row is rebuilt for the
    /// survivor with the merged name and summed count while its previous identity, band, and voice
    /// stay. The layer is rebuilt through its constructor so the automatic hints follow the moved
    /// row, and every merged-away member's row leaves it. No other role's assignment or carried
    /// row is read or written, and no matching runs.
    /// </summary>
    private static void ReconcileCastAfterMerge(
        BookFacts facts, CharacterReview merged, IReadOnlyList<CharacterReview> members)
    {
        string survivorKey = merged.CharacterId;
        CarriedCastLayer? layer = facts.CarriedCast;
        bool survivorHolds = facts.Assignments.ContainsKey(survivorKey)
            || layer?.Rows.FirstOrDefault(row => row.RoleKey == survivorKey) is { Applied: true };

        CharacterReview[] mergedAway = [.. members.Skip(1)];
        CarriedCastRow? transferred = null;
        if (!survivorHolds)
        {
            CharacterReview? donor = mergedAway
                .Where(member => HoldsAnyChoice(facts, layer, member.CharacterId))
                .OrderByDescending(member => member.PassageCount)
                .ThenByDescending(member => HoldsManualChoice(facts, layer, member.CharacterId))
                .ThenBy(AnalysisResult.IdentityRank)
                .ThenBy(member => member.CharacterId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (donor is not null)
            {
                CarriedCastRow? donorRow = layer?.Rows.FirstOrDefault(row => row.RoleKey == donor.CharacterId);
                if (facts.Assignments.TryGetValue(donor.CharacterId, out CastAssignment? donation))
                {
                    facts.Assignments.Remove(donor.CharacterId);
                    facts.Assignments[survivorKey] = donation;
                    facts.CastingNotes.Remove(survivorKey);
                }
                if (donorRow is { Applied: true })
                {
                    transferred = donorRow with
                    {
                        RoleKey = survivorKey,
                        CharacterId = survivorKey,
                        DisplayName = merged.DisplayName,
                        PassageCount = merged.PassageCount,
                        DropReason = null,
                        UserDropped = false,
                    };
                }
            }
        }

        if (layer is null)
            return;
        HashSet<string> mergedAwayKeys = mergedAway
            .Select(member => member.CharacterId)
            .ToHashSet(StringComparer.Ordinal);
        var rows = layer.Rows
            .Where(row => !mergedAwayKeys.Contains(row.RoleKey))
            .Where(row => transferred is null || row.RoleKey != survivorKey)
            .ToList();
        if (transferred is not null)
            rows.Add(transferred);
        facts.CarriedCast = new CarriedCastLayer(layer.SourceFileName, rows, layer.MatchCount);
    }

    /// <summary>Whether the member holds a cast assignment or an applied carried row.</summary>
    private static bool HoldsAnyChoice(BookFacts facts, CarriedCastLayer? layer, string roleKey) =>
        facts.Assignments.ContainsKey(roleKey)
        || layer?.Rows.FirstOrDefault(row => row.RoleKey == roleKey) is { Applied: true };

    /// <summary>Whether the member's cast assignment or applied carried row carries manual provenance.</summary>
    private static bool HoldsManualChoice(BookFacts facts, CarriedCastLayer? layer, string roleKey) =>
        (facts.Assignments.TryGetValue(roleKey, out CastAssignment? held)
            && held.Provenance == VoiceProvenance.Manual)
        || layer?.Rows.FirstOrDefault(row => row.RoleKey == roleKey) is
        { Applied: true, Provenance: VoiceProvenance.Manual };

    /// <summary>
    /// Records or clears one review row's explicit casting preference. Both are whole-row
    /// decisions: setting replaces every per-original override the row carries with one
    /// row-wide value, and clearing removes every active override, including member overrides
    /// inherited through a merge, so the retained evidence speaks again. Raw evidence and the
    /// suggestion it implies are never rewritten. Refusals leave the review state untouched.
    /// </summary>
    public AnalysisResult SetCastingPreference(string characterId, CastingPreference? preference)
    {
        _state.RequireUnlocked("Changing a casting preference");
        return _state.Update(facts =>
        {
            CharacterReview character = RequireCharacter(facts, characterId);
            var overrides = new Dictionary<string, CastingPreference>();
            if (preference is not null)
                overrides[characterId] = preference.Value;
            AnalysisResult updated = facts.Analysis!.WithCharacters(
                facts.Analysis.Characters.Select(row =>
                    row.CharacterId == characterId ? character with { Overrides = overrides } : row));
            facts.Analysis = updated;
            return updated;
        });
    }

    /// <summary>
    /// Refreshes the voice catalog through the provider; the same Catalog operation every time.
    /// On a failure the last catalog the workflow holds stays exactly as it was, and the failure
    /// message comes back beside it, because a cast is judged by what the catalog says, not by how
    /// recently it said it.
    /// </summary>
    public CatalogRead RefreshCatalog(CancellationToken cancellation)
    {
        _state.RequireUnlocked("Refreshing the voice catalog");
        return RefreshCatalogCore(cancellation);
    }
}
