using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The immutable checkpoint of one conversion: the book's provenance, the frozen revisions, every
/// imported chapter with its inclusion choice, the planned speech chunks, the cast with the round
/// that produced it, the accent selection, the synthesis identity, and the output policy. It is
/// written once with <c>MoveNew</c> and never rewritten; synthesis reads only this tree and the
/// planned chunks.
/// <see cref="CastRound"/> is the frozen round the assignments were planned in, so a resume
/// replays the frozen cast and never recasts. A checkpoint written before the round was recorded
/// loads with round 0, the round it resumed in; because the field is additive, its absence needs
/// no schema migration.
/// </summary>
internal sealed record ConversionSnapshot(
    int SchemaVersion,
    string ConversionId,
    SnapshotBook Book,
    SnapshotRevisions Revisions,
    IReadOnlyList<SnapshotChapter> Chapters,
    IReadOnlyList<SynthesisChunk> Chunks,
    IReadOnlyList<SnapshotCharacter> Characters,
    IReadOnlyList<SnapshotAssignment> Assignments,
    int CastRound,
    SnapshotAccents Accents,
    SnapshotSynthesis Synthesis,
    OutputPolicy OutputPolicy)
{
    public const int CurrentSchemaVersion = 8;

    public const string ExtractionRevision = "calibre-txt-v2";
    public const string AnalysisRevision = "calibre-booknlp-attribution-v1";
    public const string ModelRevision = "booknlp-big";
    public const string ChunkingRevision = "calibre-chunk-v1";
    public const string CastingRevision = "automatic-casting-v1";

    /// <summary>The revision of the synthesis-profile rules: one native format per participating
    /// provider, recorded in that provider's own synthesis section.</summary>
    public const string SynthesisProfileRevision = "provider-native-formats-v1";

    public const string ProviderDefaultsSettings = "provider-defaults";

    /// <summary>
    /// Freezes one conversion. The cast round is the round the workflow reached, recorded beside
    /// the assignments it planned, so a resume replays that frozen cast and never recasts. The
    /// checkpoint keeps the current schema version because the round is additive: a snapshot whose
    /// JSON lacks it loads as round 0, which is how a pre-v4 checkpoint resumes. A book with no
    /// declared title freezes under its file stem, and a cover freezes under the plain work-tree
    /// file name its bytes sniff to, never the EPUB-internal path, so both survive the source
    /// EPUB moving away.
    /// </summary>
    public static ConversionSnapshot Create(
        ImportResult import,
        AnalysisResult analysis,
        IReadOnlyList<SynthesisChunk> chunks,
        CastReadiness readiness,
        IReadOnlyList<CastRole> roles,
        Func<CastRole, CastAssignment?> assignment,
        Func<CastRole, VoiceReference?>? fallback,
        int castRound,
        AccentSelection accents,
        SynthesisIdentity identity,
        int requestedConcurrency,
        int effectiveConcurrency,
        bool concurrencyCapped,
        OutputPolicy outputPolicy)
    {
        if (readiness.Problems.Count > 0)
        {
            throw new ConversionFailedException(
                ConversionStage.Checkpoint,
                "The cast is not ready to freeze: "
                + string.Join(" ", readiness.Problems.Select(problem => problem.Reason)));
        }

        var assignments = new List<SnapshotAssignment>(roles.Count);
        foreach (CastRole role in roles)
        {
            CastAssignment? heldAssignment = assignment(role);
            // A fallback row is a reserved voice, not a speaker: readiness demands it only when
            // a participating provider requires fallback voices, and an unassigned one is not
            // frozen at all. Every speaking role must still hold a voice, which readiness
            // already guarantees.
            if (heldAssignment is null && CastingEligibility.IsFallbackRole(role))
                continue;
            CastAssignment held = heldAssignment
                ?? throw new ConversionFailedException(
                    ConversionStage.Checkpoint,
                    $"The conversion cannot freeze while {role.DisplayName} has no voice assigned.");
            // The reservation is frozen with the assignment, because a resume must be able to
            // accept a chunk the role voiced with it without re-deriving the cast's fallback rule.
            VoiceReference? reserved = fallback?.Invoke(role);
            assignments.Add(new SnapshotAssignment(
                role.RoleKey,
                role.CharacterId,
                held.Voice.Provider,
                held.Voice.VoiceId,
                held.Provenance == VoiceProvenance.Manual ? "manual" : "auto",
                reserved?.Provider,
                reserved?.VoiceId,
                held.Speed ?? role.Speed));
        }

        return new ConversionSnapshot(
            CurrentSchemaVersion,
            import.ConversionId,
            new SnapshotBook(
                import.OriginalFileName,
                import.BookStem,
                import.SourceSha256,
                string.IsNullOrWhiteSpace(import.BookTitle) ? import.BookStem : import.BookTitle,
                import.Author,
                import.Language,
                import.Publisher,
                import.CoverBytes is { Length: > 0 } coverBytes
                    ? ConversionWorkTree.CoverFileName(coverBytes, import.CoverMediaType)
                    : null,
                import.CoverMediaType),
            new SnapshotRevisions(
                ExtractionRevision,
                AnalysisRevision,
                ModelRevision,
                ChunkingRevision,
                CastingRevision,
                SynthesisProfileRevision,
                identity.PackageRevision,
                identity.RuntimeRevision),
            import.Chapters
                .Select(chapter => new SnapshotChapter(chapter.SpineIndex, chapter.Title, chapter.Included))
                .ToArray(),
            [.. chunks],
            analysis.Characters
                .Select(character => new SnapshotCharacter(
                    character.CharacterId,
                    character.DisplayName,
                    character.Aliases.ToArray(),
                    character.OriginalIds.ToArray(),
                    character.Preference,
                    character.PassageCount,
                    character.Samples.ToArray(),
                    StoneText.App.Speech.VoiceAgeText.Word(character.Age)))
                .ToArray(),
            assignments,
            castRound,
            new SnapshotAccents(accents.Us, accents.Uk, accents.Other),
            new SnapshotSynthesis(
                [.. identity.Providers.Select(section => new SnapshotSynthesisProvider(
                    section.ProviderId,
                    section.ChunkLimitCharacters,
                    section.NativeFormat,
                    section.Device,
                    section.PackageRevision,
                    section.RuntimeRevision))],
                requestedConcurrency,
                effectiveConcurrency,
                concurrencyCapped,
                ProviderDefaultsSettings,
                identity.PronunciationLexiconSha256 ?? ""),
            outputPolicy);
    }

    public byte[] Serialize() => ConversionJson.SerializeToUtf8(this);
}

internal sealed record SnapshotBook(
    string SourceFileName,
    string BookStem,
    string SourceSha256,
    string? BookTitle = null,
    string? Author = null,
    string? Language = null,
    string? Publisher = null,
    string? CoverImagePath = null,
    string? CoverMediaType = null)
{
    public string EffectiveAlbum =>
        string.IsNullOrWhiteSpace(BookTitle) ? BookStem : BookTitle.Trim();

    public string? EffectiveArtist =>
        string.IsNullOrWhiteSpace(Author) ? null : Author.Trim();
}

internal sealed record SnapshotRevisions(
    string Extraction,
    string Analysis,
    string Model,
    string Chunking,
    string Casting,
    string Profile,
    string Package,
    string Runtime);

internal sealed record SnapshotChapter(int SpineIndex, string? Title, bool Included);

/// <summary>
/// One frozen cast character. Samples are additive like the cast round: a checkpoint written
/// before they were recorded loads with null, and finalization then exports no samples for that
/// character instead of failing the resume.
/// </summary>
internal sealed record SnapshotCharacter(
    string CharacterId,
    string DisplayName,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> OriginalIds,
    CastingPreference Preference,
    int PassageCount,
    IReadOnlyList<string>? Samples = null,
    string? Age = null);

/// <summary>
/// One frozen role: the voice it speaks with, and the reserved offline voice it switches to when
/// that voice's online provider fails twice. The reservation is null for a role whose voice needs
/// no network and for the two fallback rows themselves. Speed is the role's frozen speed factor:
/// additive and nullable, so a checkpoint written before it existed reads null (the provider
/// default) and resumes with the historical audio settings.
/// </summary>
internal sealed record SnapshotAssignment(
    string Role,
    string? CharacterId,
    string Provider,
    string VoiceId,
    string Provenance,
    string? FallbackProvider = null,
    string? FallbackVoiceId = null,
    double? Speed = null)
{
    /// <summary>The reserved offline voice, or null when this role has none.</summary>
    public VoiceReference? Fallback =>
        FallbackProvider is not null && FallbackVoiceId is not null
            ? new VoiceReference(FallbackProvider, FallbackVoiceId)
            : null;
}

internal sealed record SnapshotAccents(bool Us, bool Uk, bool Other);

/// <summary>
/// The frozen synthesis plan: one section per participating provider, in provider id order, beside
/// the run's concurrency and settings. A provider that synthesizes none of this book's chunks has
/// no section, so it can neither block a resume nor claim audio it did not write.
/// </summary>
internal sealed record SnapshotSynthesis(
    IReadOnlyList<SnapshotSynthesisProvider> Providers,
    int RequestedConcurrency,
    int EffectiveConcurrency,
    bool ConcurrencyCapped,
    string Settings,
    string PronunciationLexiconSha256 = "")
{
    /// <summary>The frozen section of the provider with this id, or null when it participates in nothing.</summary>
    public SnapshotSynthesisProvider? Section(string providerId) =>
        Providers.FirstOrDefault(section => string.Equals(section.ProviderId, providerId, StringComparison.Ordinal));
}

/// <summary>
/// One participating provider's frozen synthesis identity: the chunk limit it set, the native
/// format it writes, the device mode, and the catalog package revision and worker runtime revision
/// its audio was made with. The device mode and the runtime revision together name the runtime
/// variant the audio was made with, so a conversion frozen on one device never resumes on another.
/// The profile string recovery compares is the native format's own profile, so the frozen record
/// cannot disagree with itself.
/// </summary>
internal sealed record SnapshotSynthesisProvider(
    string ProviderId,
    int ChunkLimitCharacters,
    TtsAudioFormat NativeFormat,
    string? Device,
    string PackageRevision,
    string RuntimeRevision);

