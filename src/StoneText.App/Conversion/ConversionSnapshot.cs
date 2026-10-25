using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// The immutable checkpoint of one conversion: the book's provenance, the frozen revisions, every
/// imported chapter with its inclusion choice, the planned speech chunks, the cast, the accent
/// selection, the synthesis identity, and the output policy. It is written once with
/// <c>MoveNew</c> and never rewritten; synthesis reads only this tree and the planned chunks.
/// </summary>
internal sealed record ConversionSnapshot(
    int SchemaVersion,
    string ConversionId,
    SnapshotBook Book,
    SnapshotRevisions Revisions,
    IReadOnlyList<SnapshotChapter> Chapters,
    IReadOnlyList<SnapshotChunk> Chunks,
    IReadOnlyList<SnapshotCharacter> Characters,
    IReadOnlyList<SnapshotAssignment> Assignments,
    SnapshotAccents Accents,
    SnapshotSynthesis Synthesis,
    SnapshotOutputPolicy OutputPolicy)
{
    public const int CurrentSchemaVersion = 1;

    public const string ExtractionRevision = "epub-spine-v1";
    public const string AnalysisRevision = "booknlp-attribution-v1";
    public const string ModelRevision = "booknlp-big";
    public const string ChunkingRevision = "lossless-chunk-v1";
    public const string CastingRevision = "automatic-casting-v1";
    public const string SynthesisProfileRevision = "edge-default-mp3-24khz-mono-96kbps-v1";
    public const string ProviderDefaultsSettings = "provider-defaults";

    public static ConversionSnapshot Create(
        ImportResult import,
        AnalysisResult analysis,
        IReadOnlyList<SynthesisChunk> chunks,
        CastReadiness readiness,
        IReadOnlyList<CastRole> roles,
        Func<CastRole, CastAssignment?> assignment,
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
            CastAssignment held = assignment(role)
                ?? throw new ConversionFailedException(
                    ConversionStage.Checkpoint,
                    $"The conversion cannot freeze while {role.DisplayName} has no voice assigned.");
            assignments.Add(new SnapshotAssignment(
                role.RoleKey,
                role.CharacterId,
                held.Voice.Provider,
                held.Voice.VoiceId,
                held.Provenance == VoiceProvenance.Manual ? "manual" : "auto"));
        }

        return new ConversionSnapshot(
            CurrentSchemaVersion,
            import.ConversionId,
            new SnapshotBook(import.OriginalFileName, import.BookStem, import.SourceSha256),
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
                .Select(chapter => new SnapshotChapter(chapter.SpineIndex, chapter.SourceHref, chapter.Title, chapter.Included))
                .ToArray(),
            chunks
                .Select(chunk => new SnapshotChunk(
                    chunk.Index, chunk.ChunkId, chunk.SpineIndex, chunk.Role, chunk.Text, chunk.TextSha256))
                .ToArray(),
            analysis.Characters
                .Select(character => new SnapshotCharacter(
                    character.CharacterId,
                    character.DisplayName,
                    character.Aliases.ToArray(),
                    character.OriginalIds.ToArray(),
                    character.Preference,
                    character.PassageCount))
                .ToArray(),
            assignments,
            new SnapshotAccents(accents.Us, accents.Uk, accents.Other),
            new SnapshotSynthesis(
                identity.ProviderId,
                identity.ChunkLimitCharacters,
                requestedConcurrency,
                effectiveConcurrency,
                concurrencyCapped,
                ProviderDefaultsSettings,
                EdgeProvider.OutputContainer,
                EdgeProvider.OutputSampleRateHz,
                EdgeProvider.OutputChannels,
                EdgeProvider.OutputTargetBitrateBps,
                identity.OutputProfile,
                identity.PackageRevision,
                identity.RuntimeRevision),
            new SnapshotOutputPolicy(
                outputPolicy.Container,
                outputPolicy.RateControl,
                outputPolicy.Channels,
                outputPolicy.NominalBitrateBps,
                outputPolicy.CompressionLevel,
                new SnapshotNaming(outputPolicy.NamingScheme, outputPolicy.NamingWidth, outputPolicy.ChapterStep)));
    }

    public byte[] Serialize() => ConversionJson.SerializeToUtf8(this);
}

internal sealed record SnapshotBook(string SourceFileName, string BookStem, string SourceSha256);

internal sealed record SnapshotRevisions(
    string Extraction,
    string Analysis,
    string Model,
    string Chunking,
    string Casting,
    string Profile,
    string Package,
    string Runtime);

internal sealed record SnapshotChapter(int SpineIndex, string SourceHref, string? Title, bool Included);

internal sealed record SnapshotChunk(int Index, string ChunkId, int ChapterSpineIndex, string Role, string Text, string TextSha256);

internal sealed record SnapshotCharacter(
    string CharacterId,
    string DisplayName,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> OriginalIds,
    CastingPreference Preference,
    int PassageCount);

internal sealed record SnapshotAssignment(string Role, string? CharacterId, string Provider, string VoiceId, string Provenance);

internal sealed record SnapshotAccents(bool Us, bool Uk, bool Other);

internal sealed record SnapshotSynthesis(
    string ProviderId,
    int ChunkLimitCharacters,
    int RequestedConcurrency,
    int EffectiveConcurrency,
    bool ConcurrencyCapped,
    string Settings,
    string Container,
    int SampleRateHz,
    int Channels,
    int TargetBitrateBps,
    string Profile,
    string PackageRevision,
    string RuntimeRevision);

internal sealed record SnapshotOutputPolicy(
    string Container,
    string RateControl,
    string Channels,
    int NominalBitrateBps,
    int CompressionLevel,
    SnapshotNaming Naming);

internal sealed record SnapshotNaming(string Scheme, int Width, int ChapterStep);
