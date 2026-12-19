using System.Runtime.ExceptionServices;
using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The final folder before the first new encode: the collision gate, the reuse of parts the record already proves, and the part identity that reuse and the finalization gate both read.
/// </summary>
internal sealed partial class ConversionExportRun
{
    /// <summary>
    /// Prepares the final folder and reuses already-recorded parts before any new encode starts.
    /// A pre-existing folder this conversion did not write is a collision, never an overwrite;
    /// unrecorded part files and siblings are discarded and regenerated.
    /// </summary>
    public void Prepare()
    {
        OpusExportPolicy.RequireValid(_snapshot.OutputPolicy);
        string policyIdentity = OpusExportPolicy.Identity(_snapshot.OutputPolicy);

        if (Directory.Exists(_bookDirectory))
        {
            string metadataName = BookOutput.MetadataFileName(_bookFolderName);
            string? coverName = ExpectedCoverFileName();
            string? m4bName = IsM4bAac ? BookOutput.M4bFileName(_snapshot.Book.BookStem) : null;
            foreach (string file in Directory.EnumerateFiles(_bookDirectory))
            {
                string name = Path.GetFileName(file);
                if (!_partsByName.ContainsKey(name)
                    && !string.Equals(name, metadataName, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, coverName, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, m4bName, StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ConversionFailedException(
                        ConversionStage.Export,
                        $"The final book folder already contains a file this conversion did not write: {file}. "
                        + "The export never overwrites an existing output location.");
                }
            }
        }

        var recordedNames = new HashSet<string>(_recovery.Parts.Select(part => part.FileName), StringComparer.Ordinal);
        if (Directory.Exists(_bookDirectory))
        {
            foreach (string file in Directory.EnumerateFiles(_bookDirectory))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                    || (_partsByName.ContainsKey(name) && !recordedNames.Contains(name)))
                {
                    // A crash between the atomic move and the record write leaves a final part
                    // with no entry; only the record makes a part complete, so it is discarded.
                    AtomicFile.DeleteQuietly(file);
                }
            }
        }

        if (IsM4bAac && Directory.Exists(_tree.Temp))
        {
            foreach (string file in Directory.EnumerateFiles(_tree.Temp))
            {
                string name = Path.GetFileName(file);
                if (_partsByName.ContainsKey(name) && !recordedNames.Contains(name))
                {
                    // The same unrecorded-part rule in the work tree, where M4B parts live.
                    AtomicFile.DeleteQuietly(file);
                }
            }
        }

        CopyCoverImage();

        IReadOnlyList<RecoveryPart> recordedParts = _recovery.Parts;
        var checks = new PartCheck[recordedParts.Count];
        Parallel.For(
            0,
            recordedParts.Count,
            new ParallelOptions { MaxDegreeOfParallelism = _validationParallelism },
            index =>
            {
                RecoveryPart recorded = recordedParts[index];
                string path = PartFilePath(recorded.FileName);
                if (!_partsByName.TryGetValue(recorded.FileName, out PlannedPart? planned))
                {
                    checks[index] = new PartCheck(
                        recorded,
                        null,
                        path,
                        Valid: false,
                        new ConversionFailedException(
                            ConversionStage.Export,
                            $"The recovery record names part '{recorded.FileName}', which the frozen snapshot does not plan. "
                            + "The conversion identity was reallocated; restore the original inputs or discard the conversion."));
                    return;
                }
                try
                {
                    AssertPlanIdentity(recorded, planned, policyIdentity);
                    bool valid = IsRecordedFileValid(path, recorded, planned);
                    checks[index] = new PartCheck(recorded, planned, path, valid, Failure: null);
                }
                catch (Exception ex)
                {
                    checks[index] = new PartCheck(recorded, planned, path, Valid: false, ex);
                }
            });

        foreach (PartCheck check in checks)
        {
            if (check.Failure is not null)
                ExceptionDispatchInfo.Capture(check.Failure).Throw();
            if (check.Valid)
            {
                MarkPartComplete(check.Planned!, announce: false);
                continue;
            }

            AtomicFile.DeleteQuietly(check.Path);
            _recovery.RemovePart(check.Recorded.FileName);
        }
    }

    private sealed record PartCheck(
        RecoveryPart Recorded, PlannedPart? Planned, string Path, bool Valid, Exception? Failure);

    /// <summary>The plain cover file name this conversion's folder may hold, from the frozen
    /// checkpoint; a checkpoint naming a package-internal path expects no cover file.</summary>
    private string? ExpectedCoverFileName()
    {
        string? stored = _snapshot.Book.CoverImagePath;
        return stored is not null
            && string.Equals(Path.GetFileName(stored), stored, StringComparison.Ordinal)
            && stored.StartsWith("cover.", StringComparison.OrdinalIgnoreCase)
                ? stored
                : null;
    }

    /// <summary>
    /// Copies the work-tree cover beside the audio parts, where players discover it. The copy is
    /// this conversion's own: identical bytes stay untouched on a resume, and different bytes are
    /// replaced atomically from the frozen tree cover.
    /// </summary>
    private void CopyCoverImage()
    {
        string? source = CoverPathFor();
        if (source is null)
            return;
        string destination = BookOutput.CoverPath(
            _booksParent, _bookFolderName, Path.GetFileName(source));
        try
        {
            EnsureBookDirectory();
            byte[] bytes = File.ReadAllBytes(source);
            if (File.Exists(destination)
                && File.ReadAllBytes(destination).AsSpan().SequenceEqual(bytes))
                return;
            AtomicFile.WriteAllBytesAtomic(destination, bytes, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConversionFailedException(
                ConversionStage.Export,
                $"The cover image could not be copied into the book folder: {ex.Message}");
        }
    }

    private string EnsureBookDirectory()
    {
        lock (_lock)
        {
            if (!_directoryEnsured)
            {
                Directory.CreateDirectory(_booksParent);
                Directory.CreateDirectory(_bookDirectory);
                _directoryEnsured = true;
            }
            return _bookDirectory;
        }
    }

    /// <summary>
    /// Marks one part complete and reports the new count. <paramref name="announce"/> is false for
    /// a part an earlier attempt already recorded, so a resume counts it without claiming it as
    /// this run's work.
    /// </summary>
    private void MarkPartComplete(PlannedPart part, bool announce)
    {
        int completed;
        lock (_lock)
        {
            if (!_completedParts.Add(part.FileName))
                return;
            _remainingByChapter[part.SpineIndex].Remove(part);
            completed = _completedPartCount + 1;
            _completedPartCount = completed;
        }
        _partCommitted?.Invoke(completed, announce ? part : null);
    }

    private bool IsRecordedFileValid(string path, RecoveryPart recorded, PlannedPart planned)
    {
        if (!File.Exists(path))
            return false;
        EncodedPart inspected;
        try
        {
            inspected = _encoder.Inspect(
                path,
                TagExpectationFor(_chaptersBySpine[planned.SpineIndex], planned),
                _cancellation);
        }
        catch (Exception ex) when (ex is OpusEncodingException or FfmpegUnavailableException)
        {
            return false;
        }
        return CommittedAudio.VerifyPart(
            inspected,
            AtomicFile.Sha256HexOfFile(path),
            new CommittedPartExpectation(recorded.FileName),
            new CommittedPartClaim(recorded.ContentSha256, recorded.Format, recorded.DurationSeconds))
            is CommittedPartVerdict.Accepted;
    }

    /// <summary>Whether this frozen policy exports one M4B book instead of Ogg Opus parts.</summary>
    private bool IsM4bAac => _snapshot.OutputPolicy.IsM4bAac;

    /// <summary>
    /// The file of one part: beside the other parts in the book folder for Ogg Opus, or in the
    /// work tree temporary area for M4B, where the parts stay until finalization packages them
    /// into the single book file and cleanup removes the tree.
    /// </summary>
    private string PartFilePath(string fileName) =>
        IsM4bAac ? _tree.TempFile(fileName) : Path.Combine(_bookDirectory, fileName);

    /// <summary>The durable recorded location of one part, in the same place its file lives.</summary>
    private string RelativePartPath(string fileName) =>
        IsM4bAac
            ? ConversionWorkTree.RelativeTempPath(fileName)
            : BookOutput.RelativeAudioPath(_bookFolderName, fileName);

    /// <summary>
    /// The one definition of part identity: a recorded part is the planned part when it names the
    /// same file and carries the same chapter ordinal, spine index, part index, part count, track
    /// number, and ordered chunk ids. Export reuse and the finalization gate both read this.
    /// </summary>
    internal static bool SamePlanIdentity(RecoveryPart recorded, PlannedPart planned) =>
        string.Equals(recorded.FileName, planned.FileName, StringComparison.Ordinal)
        && recorded.ChapterOrdinal == planned.ChapterOrdinal
        && recorded.SpineIndex == planned.SpineIndex
        && recorded.PartIndex == planned.PartIndex
        && recorded.PartCount == planned.PartCount
        && recorded.TrackNumber == planned.TrackNumber
        && recorded.Inputs.Select(input => input.ChunkId)
            .SequenceEqual(planned.Chunks.Select(chunk => chunk.ChunkId), StringComparer.Ordinal);

    private void AssertPlanIdentity(RecoveryPart recorded, PlannedPart planned, string policyIdentity)
    {
        if (!SamePlanIdentity(recorded, planned))
        {
            throw new ConversionFailedException(
                ConversionStage.Export,
                $"The recorded part '{recorded.FileName}' no longer matches the frozen part plan. "
                + "Part identities never reallocate while resuming; restore the original inputs or discard the conversion.");
        }
        if (!string.Equals(recorded.OutputPolicyIdentity, policyIdentity, StringComparison.Ordinal)
            || !string.Equals(
                recorded.RelativePath,
                RelativePartPath(recorded.FileName),
                StringComparison.Ordinal))
        {
            throw new ConversionFailedException(
                ConversionStage.Export,
                $"The recorded part '{recorded.FileName}' was produced with a different output policy or location. "
                + "The conversion is not re-encoded under new settings; restore the original inputs or discard the conversion.");
        }
    }
}
