using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The final part of a conversion: verify that every recorded part file is still the bytes the
/// export committed, build the exported metadata record once, and write the two metadata copies.
/// An existing copy with different bytes is overwritten only when it is the conversion's own
/// stale copy — a copy an earlier finalize attempt committed, recognized because its parsed
/// document names this conversion id — and any other differing copy, including an unreadable or
/// malformed document, is a visible failure that leaves the file untouched. Ownership is an
/// identity, not a byte hash: re-encoding a part changes the metadata bytes, and a second
/// re-encode generation would no longer match any recorded hash. Each copy is attempted even
/// when the other fails, and each outcome is recorded in recovery.json so a resumed conversion
/// writes only the missing or the conversion's own stale copy. This phase performs no cleanup,
/// so a finalized conversion stays unfinished.
/// </summary>
internal static class ConversionFinalization
{
    /// <summary>
    /// Verifies the exported parts, writes both metadata copies, and returns the committed state.
    /// A part that no longer matches its record, or a metadata copy that could not commit, raises a
    /// typed finalization failure that leaves the record resumable.
    /// </summary>
    public static RecoveryFinalization Run(
        ConversionSnapshot snapshot,
        PartPlan plan,
        string booksParent,
        ConversionRecoveryLedger recovery,
        int parallelism,
        IM4bPackager? m4bPackager = null,
        ConversionWorkTree? workTree = null)
    {
        string folderName = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        string bookDirectory = Path.Combine(booksParent, folderName);
        if (snapshot.OutputPolicy.IsM4bAac && (m4bPackager is null || workTree is null))
        {
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                "The M4B packager is not wired, so the single-file book cannot be packaged. "
                + "The conversion stays unfinished with finalization pending.");
        }
        // The content hash of the earlier attempt, kept in the record until both copies commit.
        // It is record-keeping only: whether an existing copy is this conversion's own is decided
        // by the conversion id inside the parsed document, because a re-encoded part changes the
        // rebuilt bytes on every generation.
        string? previousContentSha256 = recovery.Finalization?.ContentSha256;
        IReadOnlyList<RecoveryPart> parts = recovery.Parts;
        bool[] present = new bool[parts.Count];
        Parallel.For(
            0,
            parts.Count,
            new ParallelOptions { MaxDegreeOfParallelism = parallelism },
            index =>
            {
                RecoveryPart part = parts[index];
                present[index] = MatchesRecordedPart(RecordedPartPath(snapshot, bookDirectory, workTree, part.FileName), part);
            });
        for (int index = 0; index < parts.Count; index++)
        {
            if (present[index])
                continue;
            RecoveryPart part = parts[index];
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                $"The exported part '{part.FileName}' is missing or changed, so finalization cannot confirm the exported book. "
                + "The conversion stays unfinished with finalization pending; Resume exports the part again.",
                chapterSpineIndex: part.SpineIndex,
                partFileName: part.FileName);
        }

        if (snapshot.OutputPolicy.IsM4bAac)
            PackageM4b(snapshot, plan, bookDirectory, parts, m4bPackager!, workTree!);

        byte[] metadata = ConversionJson.SerializeToUtf8(ExportedBookMetadata.Build(snapshot, plan, parts));
        string contentSha256 = AtomicFile.Sha256Hex(metadata);
        string folderRelative = BookOutput.RelativeAudioMetadataPath(folderName);
        string parentRelative = BookOutput.RelativeParentMetadataPath(folderName);

        string audioPath = BookOutput.AudioMetadataPath(booksParent, folderName);
        string parentPath = BookOutput.ParentMetadataPath(booksParent, folderName);
        (CopyInspection audioInspection, string? audioFailure) = InspectCopy(audioPath, metadata, snapshot.ConversionId);
        (CopyInspection parentInspection, string? parentFailure) = InspectCopy(parentPath, metadata, snapshot.ConversionId);
        bool audioCommitted = audioInspection == CopyInspection.Committed;
        bool parentCommitted = parentInspection == CopyInspection.Committed;

        // Each record carries the flags known when it is written. A crash between a successful
        // copy write and its record leaves that copy unrecorded, so a resume re-inspects both
        // copies on disk instead of trusting these flags.
        recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        if (audioInspection is CopyInspection.Missing or CopyInspection.OwnStale)
        {
            (audioCommitted, audioFailure) = WriteCopy(
                audioPath, metadata, overwrite: audioInspection == CopyInspection.OwnStale);
            recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        }
        if (parentInspection is CopyInspection.Missing or CopyInspection.OwnStale)
        {
            (parentCommitted, parentFailure) = WriteCopy(
                parentPath, metadata, overwrite: parentInspection == CopyInspection.OwnStale);
            recovery.RecordFinalization(BuildState(audioCommitted, parentCommitted));
        }

        var failures = new List<string>(2);
        if (audioFailure is not null)
            failures.Add($"The metadata copy beside the audio was not committed: {audioFailure}");
        if (parentFailure is not null)
            failures.Add($"The metadata copy above the book folder was not committed: {parentFailure}");
        if (failures.Count > 0)
        {
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                string.Join(" ", failures)
                + " The conversion stays unfinished with finalization pending; Resume writes the missing copy.");
        }
        return BuildState(audioCommitted, parentCommitted);

        // Until both copies hold the rebuilt bytes, an intermediate record keeps the content hash of
        // the earlier attempt, because that is the bytes this conversion most recently committed.
        // Ownership of an existing copy never depends on it: the parsed document's conversion id
        // decides. The completed record carries the new hash, which is the bytes both copies hold.
        RecoveryFinalization BuildState(bool audioCopyCommitted, bool parentCommitted) =>
            new(
                folderRelative,
                parentRelative,
                audioCopyCommitted && parentCommitted ? contentSha256 : previousContentSha256 ?? contentSha256,
                audioCopyCommitted,
                parentCommitted,
                audioCopyCommitted && parentCommitted,
                CleanupPending: true);
    }

    /// <summary>
    /// The file of one recorded part where finalization reads it: the book folder for Ogg Opus
    /// parts, the work tree temporary area for the AAC parts of an M4B book.
    /// </summary>
    private static string RecordedPartPath(
        ConversionSnapshot snapshot, string bookDirectory, ConversionWorkTree? workTree, string fileName) =>
        snapshot.OutputPolicy.IsM4bAac && workTree is not null
            ? workTree.TempFile(fileName)
            : Path.Combine(bookDirectory, fileName);

    /// <summary>
    /// Packages the recorded AAC parts into the single M4B book: chapter markers aggregate the
    /// probed durations of every part of a chapter, the book tags come from the frozen snapshot,
    /// and the cover attaches from the work tree. A packaging or verification failure leaves the
    /// conversion unfinished so a resume packages again from the same parts.
    /// </summary>
    private static void PackageM4b(
        ConversionSnapshot snapshot,
        PartPlan plan,
        string bookDirectory,
        IReadOnlyList<RecoveryPart> parts,
        IM4bPackager packager,
        ConversionWorkTree workTree)
    {
        Dictionary<string, RecoveryPart> recorded = parts.ToDictionary(part => part.FileName, StringComparer.Ordinal);
        var chapterInputs = new List<M4bChapterInput>(plan.Chapters.Count);
        foreach (PlannedChapter chapter in plan.Chapters)
        {
            var durations = new List<double>(chapter.Parts.Count);
            foreach (PlannedPart part in chapter.Parts)
            {
                if (!recorded.TryGetValue(part.FileName, out RecoveryPart? recordedPart))
                {
                    throw new ConversionFailedException(
                        ConversionStage.Finalize,
                        $"The planned part '{part.FileName}' has no committed export record, so the export must complete before finalization.",
                        chapterSpineIndex: part.SpineIndex,
                        partFileName: part.FileName);
                }
                durations.Add(recordedPart.DurationSeconds);
            }
            string title = string.IsNullOrWhiteSpace(chapter.Title)
                ? $"Chapter {chapter.ChapterOrdinal}"
                : chapter.Title.Trim();
            chapterInputs.Add(new M4bChapterInput(title, durations));
        }

        var metadata = new M4bBookMetadata(
            snapshot.Book.EffectiveAlbum,
            snapshot.Book.EffectiveArtist,
            snapshot.Book.EffectiveAlbum,
            M4bFfMetadata.BuildChapters(chapterInputs));
        string destination = Path.Combine(bookDirectory, BookOutput.M4bFileName(snapshot.Book.BookStem));
        var request = new M4bPackageRequest(
            destination,
            [.. plan.Parts.Select(part => workTree.TempFile(part.FileName))],
            workTree.Temp,
            metadata,
            workTree.RecordedCover(snapshot.Book.CoverImagePath));
        try
        {
            packager.Package(request, CancellationToken.None);
        }
        catch (Exception ex) when (ex is M4bPackagingException or FfmpegUnavailableException or OpusEncodingException)
        {
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                $"The M4B book could not be packaged: {ex.Message} "
                + "The conversion stays unfinished with finalization pending; Resume packages the book again.");
        }
        catch (IOException ex)
        {
            throw new ConversionFailedException(
                ConversionStage.Finalize,
                $"The M4B book could not be packaged: {ex.Message} "
                + "The conversion stays unfinished with finalization pending; Resume packages the book again.");
        }
    }

    private static bool MatchesRecordedPart(string path, RecoveryPart part)
    {
        try
        {
            return File.Exists(path)
                && string.Equals(
                    AtomicFile.Sha256HexOfFile(path), part.ContentSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reports one metadata copy's pre-existing state without touching it. An absent file is
    /// missing and carries no failure; identical bytes are committed. Different bytes are this
    /// conversion's own stale copy when the parsed document names this conversion id — that copy
    /// is not committed but may be overwritten atomically. Every other differing copy, including
    /// one that cannot be read or parsed as a JSON object with that id, is a foreign failure,
    /// because foreign metadata is never overwritten.
    /// </summary>
    private static (CopyInspection State, string? Failure) InspectCopy(
        string path, byte[] bytes, string conversionId)
    {
        try
        {
            if (!File.Exists(path))
                return (CopyInspection.Missing, null);
            byte[] existing = File.ReadAllBytes(path);
            if (existing.AsSpan().SequenceEqual(bytes))
                return (CopyInspection.Committed, null);
            if (NamesConversion(existing, conversionId))
                return (CopyInspection.OwnStale, null);
            return (CopyInspection.Foreign,
                $"'{path}' already exists with different metadata, and existing metadata is never overwritten.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (CopyInspection.Foreign, $"'{path}' could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Reports whether a metadata document was written by this conversion. The document's
    /// snake_case <c>conversion_id</c> is the identity, so a re-encoded part's different bytes do
    /// not make the copy foreign. Anything malformed or unexpected is not this conversion's.
    /// </summary>
    private static bool NamesConversion(byte[] document, string conversionId)
    {
        try
        {
            using JsonDocument parsed = JsonDocument.Parse(document);
            return parsed.RootElement.ValueKind == JsonValueKind.Object
                && parsed.RootElement.TryGetProperty("conversion_id", out JsonElement id)
                && id.ValueKind == JsonValueKind.String
                && string.Equals(id.GetString(), conversionId, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes one metadata copy. A missing copy is created without replacing anything that
    /// appeared in between; this conversion's own stale copy is replaced atomically.
    /// </summary>
    private static (bool Committed, string? Failure) WriteCopy(string path, byte[] bytes, bool overwrite)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllBytesAtomic(path, bytes, overwrite);
            return (true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"'{path}' could not be written: {ex.Message}");
        }
    }

    /// <summary>What an existing metadata copy is, as far as this conversion can tell.</summary>
    private enum CopyInspection
    {
        /// <summary>No file at the path.</summary>
        Missing,

        /// <summary>The file holds exactly the rebuilt metadata.</summary>
        Committed,

        /// <summary>The file holds this conversion's earlier metadata and may be replaced.</summary>
        OwnStale,

        /// <summary>The file holds metadata this conversion did not write; it is never replaced.</summary>
        Foreign,
    }
}
