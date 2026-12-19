using StoneText.App.Analysis;
using StoneText.App.Workflow;

namespace StoneText.App.Conversion;

/// <summary>
/// The exported book metadata record written beside the finished audio. It describes what the
/// frozen conversion produced from the snapshot and the committed part records only, so it never
/// names a work tree, a native chunk file, or any other temporary location.
/// </summary>
internal sealed record ExportedBookMetadata(
    int SchemaVersion,
    string ConversionId,
    ExportedSource Source,
    SnapshotRevisions Revisions,
    IReadOnlyList<ExportedChapter> Chapters,
    IReadOnlyList<ExportedCharacter> Characters,
    IReadOnlyList<ExportedAssignment> Assignments,
    ExportedCasting Casting,
    IReadOnlyList<ExportedPart> Parts)
{
    /// <summary>
    /// Schema 2 removes EPUB hrefs and identifies chapters by Calibre order and title. The
    /// carry-over reader ignores schema and reads only characters and assignments.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// Builds the record in plan order. The build is the finalization gate: a planned part without
    /// exactly one matching committed part, or a committed part the plan does not contain, stops
    /// finalization because the exported book would not be the frozen one.
    /// </summary>
    public static ExportedBookMetadata Build(
        ConversionSnapshot snapshot, PartPlan plan, IReadOnlyList<RecoveryPart> parts)
    {
        Dictionary<string, RecoveryPart> recorded = [];
        foreach (RecoveryPart part in parts)
        {
            if (!recorded.TryAdd(part.FileName, part))
            {
                throw new ConversionFailedException(
                    ConversionStage.Finalize,
                    $"The export record names part '{part.FileName}' more than once, so the export must complete before finalization.");
            }
        }

        Dictionary<int, PlannedChapter> chaptersBySpine = plan.Chapters.ToDictionary(chapter => chapter.SpineIndex);
        var exportedParts = new List<ExportedPart>(plan.Parts.Count);
        foreach (PlannedPart planned in plan.Parts)
        {
            if (!recorded.Remove(planned.FileName, out RecoveryPart? part))
            {
                throw new ConversionFailedException(
                    ConversionStage.Finalize,
                    $"The planned part '{planned.FileName}' has no committed export record, so the export must complete before finalization.",
                    chapterSpineIndex: planned.SpineIndex,
                    partFileName: planned.FileName);
            }
            if (!ConversionExportRun.SamePlanIdentity(part, planned))
            {
                throw new ConversionFailedException(
                    ConversionStage.Finalize,
                    $"The committed part '{part.FileName}' does not match the frozen part plan, so the export must complete before finalization.",
                    chapterSpineIndex: planned.SpineIndex,
                    partFileName: planned.FileName);
            }
            PlannedChapter chapter = chaptersBySpine[planned.SpineIndex];
            exportedParts.Add(new ExportedPart(
                part.FileName,
                part.ChapterOrdinal,
                part.SpineIndex,
                chapter.Title,
                part.PartIndex,
                part.PartCount,
                part.TrackNumber,
                [.. part.Inputs.Select(input => input.ChunkId)],
                part.DurationSeconds,
                new ExportedAudio(
                    part.Format.Container,
                    part.Format.Codec,
                    part.Format.SampleRateHz,
                    part.Format.Channels,
                    part.Format.NominalBitrateBps),
                new ExportedOutputPolicy(
                    snapshot.OutputPolicy.Container,
                    snapshot.OutputPolicy.RateControl,
                    snapshot.OutputPolicy.Channels,
                    snapshot.OutputPolicy.NominalBitrateBps,
                    snapshot.OutputPolicy.CompressionLevel,
                    snapshot.OutputPolicy.SentenceGapMs,
                    snapshot.OutputPolicy.ParagraphGapMs,
                    snapshot.OutputPolicy.ChapterGapMs,
                    snapshot.OutputPolicy.HeadingGapMs,
                    snapshot.OutputPolicy.SceneBreakGapMs,
                    snapshot.OutputPolicy.RoleSwitchGapMs,
                    snapshot.OutputPolicy.NamingScheme,
                    plan.NamingWidth,
                    snapshot.OutputPolicy.ChapterStep)));
        }

        if (recorded.Count > 0)
        {
            string unknown = recorded.Keys.Order(StringComparer.Ordinal).First();
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                $"The export record names part '{unknown}', which the frozen snapshot does not plan, "
                + "so the export must complete before finalization.",
                partFileName: unknown);
        }

        return new ExportedBookMetadata(
            CurrentSchemaVersion,
            snapshot.ConversionId,
            new ExportedSource(snapshot.Book.SourceFileName, snapshot.Book.BookStem, snapshot.Book.SourceSha256),
            snapshot.Revisions,
            [.. snapshot.Chapters.Select(chapter => new ExportedChapter(
                chapter.SpineIndex, chapter.Title, chapter.Included))],
            [.. snapshot.Characters.Select(character => new ExportedCharacter(
                character.CharacterId,
                character.DisplayName,
                character.Aliases,
                character.OriginalIds,
                character.Preference,
                character.PassageCount,
                [.. (character.Samples ?? []).Take(3)]))],
            [.. snapshot.Assignments.Select(assignment => new ExportedAssignment(
                assignment.Role, assignment.CharacterId, assignment.Provider, assignment.VoiceId, assignment.Provenance))],
            new ExportedCasting(snapshot.Accents.Us, snapshot.Accents.Uk, snapshot.Accents.Other),
            exportedParts);
    }
}

/// <summary>The imported book the conversion started from.</summary>
internal sealed record ExportedSource(string FileName, string BookStem, string SourceSha256);

/// <summary>One imported chapter's identity and inclusion choice; the title is provenance only.</summary>
internal sealed record ExportedChapter(int SpineIndex, string? Title, bool Included);

/// <summary>
/// One cast character with the merge membership the conversion was cast from, plus up to three
/// dialogue samples the carry-over judge reads. Samples are additive: documents written before
/// they were recorded carry no samples member, and the carry-over reader loads those as null.
/// </summary>
internal sealed record ExportedCharacter(
    string CharacterId,
    string DisplayName,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> OriginalIds,
    CastingPreference Preference,
    int PassageCount,
    IReadOnlyList<string>? Samples = null);

/// <summary>One effective provider-qualified voice choice and how it was made.</summary>
internal sealed record ExportedAssignment(
    string Role, string? CharacterId, string Provider, string VoiceId, string Provenance);

/// <summary>The accent inputs the cast was selected with.</summary>
internal sealed record ExportedCasting(bool Us, bool Uk, bool Other);

/// <summary>One produced audio part: naming, ordered inputs, measured duration, audio, and policy.</summary>
internal sealed record ExportedPart(
    string FileName,
    int ChapterOrdinal,
    int SpineIndex,
    string? ChapterTitle,
    int PartIndex,
    int PartCount,
    int TrackNumber,
    IReadOnlyList<string> ChunkIds,
    double DurationSeconds,
    ExportedAudio Audio,
    ExportedOutputPolicy OutputPolicy);

internal sealed record ExportedAudio(
    string Container, string Codec, int SampleRateHz, int Channels, int NominalBitrateBps);

internal sealed record ExportedOutputPolicy(
    string Container,
    string RateControl,
    string Channels,
    int NominalBitrateBps,
    int CompressionLevel,
    int SentenceGapMs,
    int ParagraphGapMs,
    int ChapterGapMs,
    int HeadingGapMs,
    int SceneBreakGapMs,
    int RoleSwitchGapMs,
    string NamingScheme,
    int NamingWidth,
    int ChapterStep);
