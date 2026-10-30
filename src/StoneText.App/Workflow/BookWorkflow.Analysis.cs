using System.Security.Cryptography;
using StoneText.App.Analysis;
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
    /// Reads every held provider's catalog and reports what arrived. A successful read replaces the
    /// held catalog and its per-provider revisions. A failed read changes nothing: the previous
    /// catalog stays exactly as it was, because the cast is judged by what the catalog says about a
    /// voice, never by how recently it said it. The failure message is returned for the screen to
    /// show; no caller branches on it.
    /// </summary>
    private CatalogRead RefreshCatalogCore(CancellationToken cancellation)
    {
        if (_providers.Providers.Count == 0)
            throw new InvalidOperationException("No speech provider is wired into the workflow for catalog refresh.");
        try
        {
            // Every held provider's catalog is read in registry order, which is not a preference:
            // the published catalog is their concatenation, so no voice is dropped and none wins.
            var records = new List<VoiceCatalogRecord>();
            var revisions = new List<string>();
            var byProvider = new Dictionary<string, string>(StringComparer.Ordinal);
            DateTimeOffset retrievedAt = DateTimeOffset.MinValue;
            foreach (ITtsProvider provider in _providers.Providers)
            {
                TtsCatalogResult catalog = provider.Catalog(cancellation);
                records.AddRange(catalog.Records);
                if (catalog.SourceRevision.Length > 0 && !revisions.Contains(catalog.SourceRevision, StringComparer.Ordinal))
                    revisions.Add(catalog.SourceRevision);
                if (catalog.RetrievedAt > retrievedAt)
                    retrievedAt = catalog.RetrievedAt;
                string providerId = provider.Describe().ProviderId;
                if (catalog.SourceRevision.Length > 0)
                    byProvider[providerId] = catalog.SourceRevision;
            }
            var fresh = new TtsCatalogResult(records, string.Join("+", revisions), retrievedAt);
            _state.Update(facts =>
            {
                facts.Catalog = fresh;
                facts.CatalogRevisions.Clear();
                foreach ((string providerId, string revision) in byProvider)
                    facts.CatalogRevisions[providerId] = revision;
            });
            return new CatalogRead(fresh, null);
        }
        catch (TtsFailedException failure)
        {
            return _state.Update(facts => new CatalogRead(facts.Catalog, failure.Message));
        }
    }

    /// <summary>
    /// The catalog revision each held provider's last successful refresh reported, keyed by
    /// provider id. A provider whose catalog is unknown is simply absent, so the identity capture
    /// records it as unpublished rather than borrowing another provider's revision.
    /// </summary>
    private Dictionary<string, string> CatalogRevisions() => _state.ReadCatalogRevisions();

    /// <summary>
    /// The synthesis identity a resumed run must hold, rebuilt from the frozen snapshot. Each
    /// section keeps its own provider's current usable concurrency, because capacity is scheduling
    /// only and a resume may use a different width than the first attempt; the requested width
    /// stands in for a provider the registry no longer holds.
    /// </summary>
    private SynthesisIdentity SnapshotIdentity(ConversionSnapshot snapshot) =>
        new(
            [.. snapshot.Synthesis.Providers.Select(section => new SynthesisProviderIdentity(
                section.ProviderId,
                section.ChunkLimitCharacters,
                section.NativeFormat,
                section.PackageRevision,
                section.RuntimeRevision,
                _providers.Description(section.ProviderId)?.UsableConcurrency ?? _requestedConcurrency))]);

    private static SynthesisChunk[] SnapshotChunks(ConversionSnapshot snapshot) =>
        snapshot.Chunks
            .Select(chunk => new SynthesisChunk(
                chunk.Index, chunk.ChunkId, chunk.ChapterSpineIndex, chunk.Role, chunk.Text, chunk.TextSha256))
            .ToArray();

    public ImportResult Import(string epubPath)
    {
        RequireConversionUnlocked("Import");
        if (!File.Exists(epubPath))
            throw new ImportFailedException($"EPUB file not found: {epubPath}");

        string originalFileName = Path.GetFileName(epubPath);
        string stem = SafeStem.FromFileName(originalFileName);
        string conversionId = _newConversionId();
        ConversionWorkTree tree = _workspace.CreateConversionTree(conversionId);

        // A failed extraction keeps the owned work tree: only this conversion's disposable work is
        // affected, and discarding owned work belongs to the later conversion-lifecycle tickets.
        IReadOnlyList<Chapter> chapters = EpubImporter.Import(epubPath, tree.Extraction);
        string sourceSha256 = AtomicFile.Sha256HexOfFile(epubPath);
        var result = new ImportResult(conversionId, originalFileName, stem, tree, chapters, sourceSha256);
        // Analysis belongs to one conversion: a fresh import drops the previous result; the
        // workspace resets the attempt gate when the fresh work tree is created.
        // The cast belongs to one conversion too: choices, roles, the held catalog, and the
        // automatic-casting notes reset with the analysis state they were built from. One write
        // under the book state's gate, so a screen never renders the old roles against a cleared
        // cast, and the idle status lands in the same write.
        _state.Update(facts =>
        {
            facts.Import = result;
            facts.Analysis = null;
            facts.Catalog = null;
            facts.CatalogRevisions.Clear();
            facts.Assignments.Clear();
            facts.CastingNotes.Clear();
            facts.RestoredCharacters = [];
            facts.CastingAccents = new AccentSelection(true, true, false);
            facts.ConversionStatus = IdleStatus();
        });
        return result;
    }

    /// <summary>
    /// Analyzes the included chapters with the bundled offline big-model worker and returns the
    /// ranked review result. Exactly one bundled worker process runs, it has exited before this
    /// returns, and any failure — missing assets, protocol faults, worker exit, cancellation — is
    /// a visible AnalysisFailedException with no partial or persisted result. A new attempt after
    /// a failure restarts at import with a fresh conversion identity.
    /// </summary>
    public AnalysisResult Analyze(
        IProgress<WorkerProtocol.AnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        RequireConversionUnlocked("Analysis");
        BookSnapshot book = ReadSnapshot();
        ImportResult import = book.Import
            ?? throw new AnalysisFailedException("Nothing to analyze: import an EPUB first.", AnalysisFailureKind.WorkerReported);
        _workspace.EnsureAttemptAllowed(import.ConversionId, book.Analysis is not null);
        IReadOnlyList<Chapter> included = book.IncludedChapters;
        if (included.Count == 0)
        {
            _workspace.MarkAttempted();
            throw new AnalysisFailedException("Nothing to analyze: no chapter is included.", AnalysisFailureKind.WorkerReported);
        }

        _workspace.MarkAttempted();
        AnalysisJob job = WorkerAssets.CreateJob(import, included);
        AnalysisResult result = _analyzeRun(job, cancellationToken, progress);
        // The roles and the assignments they are keyed against publish together: the analysis's
        // back and the previous book's voices are never visible at the same time.
        _state.Update(facts =>
        {
            facts.Analysis = result;
        });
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
        RequireConversionUnlocked("Renaming a character");
        return _state.Update(facts =>
        {
            CharacterReview character = RequireCharacter(facts, characterId);
            AnalysisResult updated = facts.Analysis!.WithCharacters(
                facts.Analysis.Characters.Select(row =>
                    row.CharacterId == characterId ? character with { DisplayName = displayName } : row));
            facts.Analysis = updated;
            return updated;
        });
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
        RequireConversionUnlocked("Merging characters");
        return _state.Update(facts => MergeCharactersCore(facts, characterIds));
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
        AnalysisResult updated = analysis.WithCharacters(
            analysis.Characters.Where(row => !ids.Contains(row.CharacterId)).Append(merged));
        facts.Analysis = updated;
        return updated;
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
        RequireConversionUnlocked("Changing a casting preference");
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
        RequireConversionUnlocked("Refreshing the voice catalog");
        return RefreshCatalogCore(cancellation);
    }
}
