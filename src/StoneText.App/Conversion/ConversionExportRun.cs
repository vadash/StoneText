using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The audio-export phase of one frozen conversion. It overlaps synthesis: a chapter is queued
/// only when every chunk it needs is committed and valid, so a finished chapter exports while
/// other chapters still synthesize. Output order comes from the frozen part plan, never from
/// completion order. At most the configured number of FFmpeg jobs runs at once — one job is one
/// output part and one process — and no chapter is launched before it is ready. Each part is
/// encoded to a sibling temporary file, probed and hashed, moved into place, and only then
/// recorded; a failure stops new export work with a visible reason naming the chapter and part.
/// </summary>
internal sealed class ConversionExportRun
{
    private readonly ConversionSnapshot _snapshot;
    private readonly PartPlan _plan;
    private readonly string _workRoot;
    private readonly string _booksParent;
    private readonly string _bookDirectory;
    private readonly string _bookFolderName;
    private readonly IOpusPartEncoder _encoder;
    private readonly int _concurrency;
    private readonly ConversionRecoveryLedger _recovery;
    private readonly CancellationTokenSource _conversionCancellation;
    private readonly CancellationToken _cancellation;
    private readonly Action<int>? _partCommitted;

    private readonly object _lock = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Dictionary<int, PlannedChapter> _chaptersBySpine = [];
    private readonly Dictionary<int, HashSet<int>> _chapterChunkIndices = [];
    private readonly Dictionary<int, int> _chapterCommitted = [];
    private readonly Dictionary<int, List<PlannedPart>> _remainingByChapter = [];
    private readonly Queue<PlannedChapter> _ready = new();
    private readonly HashSet<int> _queuedSpines = [];
    private readonly Dictionary<int, CommittedChunk> _committed = [];
    private readonly Dictionary<string, PlannedPart> _partsByName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _completedParts = new(StringComparer.Ordinal);
    private bool _synthesisSettled;
    private bool _started;
    private int _completedPartCount;
    private ConversionFailedException? _failure;

    public ConversionExportRun(
        ConversionSnapshot snapshot,
        PartPlan plan,
        string workRoot,
        string booksParent,
        IOpusPartEncoder encoder,
        int concurrency,
        ConversionRecoveryLedger recovery,
        CancellationTokenSource conversionCancellation,
        Action<int>? partCommitted = null)
    {
        _snapshot = snapshot;
        _plan = plan;
        _workRoot = workRoot;
        _booksParent = booksParent;
        _bookFolderName = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        _bookDirectory = Path.Combine(booksParent, _bookFolderName);
        _encoder = encoder;
        _concurrency = Math.Max(1, concurrency);
        _recovery = recovery;
        _conversionCancellation = conversionCancellation;
        _cancellation = conversionCancellation.Token;
        _partCommitted = partCommitted;

        foreach (PlannedChapter chapter in plan.Chapters)
        {
            _chaptersBySpine[chapter.SpineIndex] = chapter;
            _chapterChunkIndices[chapter.SpineIndex] = [.. chapter.Chunks.Select(chunk => chunk.Index)];
            _chapterCommitted[chapter.SpineIndex] = 0;
            _remainingByChapter[chapter.SpineIndex] = [.. chapter.Parts];
        }
        foreach (PlannedPart part in plan.Parts)
            _partsByName[part.FileName] = part;
        _completedPartCount = 0;
    }

    public ConversionFailedException? Failure => _failure;

    public int CompletedParts => Volatile.Read(ref _completedPartCount);

    public int TotalParts => _plan.TotalParts;

    public string BookDirectory => _bookDirectory;

    /// <summary>Seeds the validated committed chunks of a resumed conversion before export starts.</summary>
    public void SeedCommitted(IReadOnlyList<CommittedChunk> committed)
    {
        lock (_lock)
        {
            foreach (CommittedChunk chunk in committed)
                _committed[chunk.Chunk.Index] = chunk;
        }
    }

    /// <summary>
    /// Called once per chunk commit (and once per seeded chunk). The chapter is queued exactly
    /// when its last required chunk arrives; a later chapter's audio never waits on an exported
    /// earlier one, and an earlier chapter never waits for a later chapter to finish synthesizing.
    /// </summary>
    public void ChunkCommitted(CommittedChunk chunk)
    {
        bool ready = false;
        lock (_lock)
        {
            int spine = chunk.Chunk.SpineIndex;
            if (!_chapterChunkIndices.TryGetValue(spine, out HashSet<int>? needed))
                return;
            if (!_committed.TryAdd(chunk.Chunk.Index, chunk))
                return;
            _chapterCommitted[spine] = _chapterCommitted.GetValueOrDefault(spine) + 1;
            if (_chapterCommitted[spine] == needed.Count
                && _remainingByChapter[spine].Count > 0
                && _queuedSpines.Add(spine))
            {
                _ready.Enqueue(_chaptersBySpine[spine]);
                ready = true;
            }
        }
        if (ready)
            _signal.Release();
    }

    /// <summary>The workflow calls this once when synthesis settles (success, failure, or cancel).</summary>
    public void SettleSynthesis()
    {
        lock (_lock)
            _synthesisSettled = true;
        _signal.Release(_concurrency + 1);
    }

    public void CompleteReadiness()
    {
        lock (_lock)
        {
            foreach ((int spine, HashSet<int> needed) in _chapterChunkIndices)
            {
                int committed = needed.Count(index => _committed.ContainsKey(index));
                _chapterCommitted[spine] = committed;
                if (committed == needed.Count
                    && _remainingByChapter[spine].Count > 0
                    && _queuedSpines.Add(spine))
                {
                    _ready.Enqueue(_chaptersBySpine[spine]);
                    _signal.Release();
                }
            }
        }
    }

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
            foreach (string file in Directory.EnumerateFiles(_bookDirectory))
            {
                string name = Path.GetFileName(file);
                if (!_partsByName.ContainsKey(name)
                    && !string.Equals(name, metadataName, StringComparison.OrdinalIgnoreCase)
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

        foreach (RecoveryPart recorded in _recovery.Parts)
        {
            if (!_partsByName.TryGetValue(recorded.FileName, out PlannedPart? planned))
            {
                throw new ConversionFailedException(
                    ConversionStage.Export,
                    $"The recovery record names part '{recorded.FileName}', which the frozen snapshot does not plan. "
                    + "The conversion identity was reallocated; restore the original inputs or discard the conversion.");
            }
            AssertPlanIdentity(recorded, planned, policyIdentity);

            string path = Path.Combine(_bookDirectory, recorded.FileName);
            if (IsRecordedFileValid(path, recorded, planned))
            {
                MarkPartComplete(planned);
                continue;
            }

            AtomicFile.DeleteQuietly(path);
            _recovery.RemovePart(recorded.FileName);
        }
    }

    public async Task RunAsync()
    {
        if (_started)
            throw new InvalidOperationException("The export run may only start once.");
        _started = true;
        try
        {
            Prepare();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordFailure(null, null, ex);
            return;
        }
        CompleteReadiness();
        if (_plan.TotalParts == 0)
            return;

        Task[] workers = Enumerable.Range(0, _concurrency)
            .Select(_ => Task.Run(() => WorkerAsync()))
            .ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private async Task WorkerAsync()
    {
        while (true)
        {
            PlannedChapter? chapter = null;
            lock (_lock)
            {
                if (_failure is not null)
                    return;
                if (_ready.Count > 0)
                    chapter = _ready.Dequeue();
                else if (_synthesisSettled)
                    return;
            }
            if (chapter is null)
            {
                try
                {
                    await _signal.WaitAsync(_cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }

            try
            {
                ExportChapter(chapter);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ConversionFailedException failure)
            {
                RecordFailure(chapter, null, failure);
                return;
            }
            catch (Exception ex)
            {
                RecordFailure(chapter, null, ex);
                return;
            }
        }
    }

    private void ExportChapter(PlannedChapter chapter)
    {
        foreach (PlannedPart part in _remainingByChapter[chapter.SpineIndex].ToArray())
        {
            _cancellation.ThrowIfCancellationRequested();
            ConversionFailedException? failure = _failure;
            if (failure is not null)
                throw failure;
            if (_completedParts.Contains(part.FileName))
                continue;
            try
            {
                ExportPart(chapter, part);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ConversionFailedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw PartFailure(chapter, part, ex);
            }
        }
    }

    private void ExportPart(PlannedChapter chapter, PlannedPart part)
    {
        var inputs = new List<CommittedChunk>(part.Chunks.Count);
        lock (_lock)
        {
            foreach (SnapshotChunk chunk in part.Chunks)
            {
                if (!_committed.TryGetValue(chunk.Index, out CommittedChunk? committed))
                {
                    throw new ConversionFailedException(
                        ConversionStage.Export,
                        $"Chapter {chapter.SpineIndex} part {part.PartIndex + 1} is missing committed audio for {chunk.ChunkId}.",
                        chapterSpineIndex: chapter.SpineIndex,
                        partFileName: part.FileName);
                }
                inputs.Add(committed);
            }
        }

        string folder = EnsureBookDirectory();
        string destination = Path.Combine(folder, part.FileName);
        string temporary = AtomicFile.TemporarySibling(destination);
        try
        {
            EncodedPart encoded = _encoder.Encode(
                new PartEncodingRequest(
                    temporary,
                    inputs.Select(chunk => ConversionWorkspace.NativeAudioPath(_workRoot, chunk.Chunk.ChunkId)).ToArray(),
                    ConversionWorkspace.TempPath(_workRoot),
                    _snapshot.OutputPolicy.NominalBitrateBps,
                    _snapshot.OutputPolicy.CompressionLevel,
                    part.FileStem,
                    part.TrackNumber),
                _cancellation);
            // The encode can outlive the cancellation that stopped the conversion, so its late
            // result must not be moved or recorded.
            _cancellation.ThrowIfCancellationRequested();
            AssertDurationConsistent(part, inputs, encoded);
            string hash = AtomicFile.Sha256HexOfFile(temporary);

            AtomicFile.MoveNew(temporary, destination);
            var entry = new RecoveryPart(
                part.FileName,
                BookOutput.RelativeAudioPath(_bookFolderName, part.FileName),
                chapter.ChapterOrdinal,
                chapter.SpineIndex,
                part.PartIndex,
                part.PartCount,
                part.TrackNumber,
                OpusExportPolicy.Identity(_snapshot.OutputPolicy),
                [.. inputs.Select(chunk => new RecoveryPartInput(chunk.Chunk.ChunkId, chunk.Chunk.Index, chunk.ContentSha256))],
                hash,
                new RecoveryPartFormat(
                    "ogg_opus", encoded.Codec, encoded.SampleRateHz, encoded.Channels,
                    _snapshot.OutputPolicy.NominalBitrateBps, _snapshot.OutputPolicy.CompressionLevel),
                encoded.DurationSeconds);
            try
            {
                _recovery.CommitPart(entry);
            }
            catch
            {
                AtomicFile.DeleteQuietly(destination);
                throw;
            }
            MarkPartComplete(part);
        }
        finally
        {
            AtomicFile.DeleteQuietly(temporary);
        }
    }

    private bool _directoryEnsured;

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

    private void MarkPartComplete(PlannedPart part)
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
        _partCommitted?.Invoke(completed);
    }

    private bool IsRecordedFileValid(string path, RecoveryPart recorded, PlannedPart planned)
    {
        if (!File.Exists(path))
            return false;
        if (!string.Equals(AtomicFile.Sha256HexOfFile(path), recorded.ContentSha256, StringComparison.OrdinalIgnoreCase))
            return false;
        EncodedPart inspected;
        try
        {
            inspected = _encoder.Inspect(path, planned.FileStem, planned.TrackNumber, _cancellation);
        }
        catch (Exception ex) when (ex is OpusEncodingException or FfmpegUnavailableException)
        {
            return false;
        }
        return string.Equals(inspected.Codec, recorded.Format.Codec, StringComparison.Ordinal)
            && string.Equals(inspected.Container, "ogg", StringComparison.OrdinalIgnoreCase)
            && inspected.SampleRateHz == recorded.Format.SampleRateHz
            && inspected.Channels == recorded.Format.Channels
            && Math.Abs(inspected.DurationSeconds - recorded.DurationSeconds) <= 0.1;
    }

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
                BookOutput.RelativeAudioPath(_bookFolderName, recorded.FileName),
                StringComparison.Ordinal))
        {
            throw new ConversionFailedException(
                ConversionStage.Export,
                $"The recorded part '{recorded.FileName}' was produced with a different output policy or location. "
                + "The conversion is not re-encoded under new settings; restore the original inputs or discard the conversion.");
        }
    }

    private static void AssertDurationConsistent(PlannedPart part, IReadOnlyList<CommittedChunk> inputs, EncodedPart encoded)
    {
        double expected = inputs.Sum(input => input.DurationSeconds);
        double tolerance = Math.Max(0.25, expected * 0.01);
        if (encoded.DurationSeconds <= 0 || Math.Abs(encoded.DurationSeconds - expected) > tolerance)
        {
            throw new OpusEncodingException(
                $"Part {part.FileName} measures {encoded.DurationSeconds:0.###} s but its {inputs.Count} member "
                + $"chunk(s) total {expected:0.###} s; the ordered chunk audio was not preserved.");
        }
    }

    private void RecordFailure(PlannedChapter? chapter, PlannedPart? part, Exception failure)
    {
        ConversionFailedException typed = failure as ConversionFailedException
            ?? new ConversionFailedException(
                ConversionStage.Export,
                (failure is OpusEncodingException or FfmpegUnavailableException or InvalidOutputPolicyException)
                    ? failure.Message
                    : $"The export stopped unexpectedly: {failure.Message}",
                chapterSpineIndex: chapter?.SpineIndex,
                partFileName: part?.FileName);
        if (Interlocked.CompareExchange(ref _failure, typed, null) is not null)
            return;
        // A failed export stops new export work and ends the conversion; synthesis for other
        // chapters is cancelled through the conversion's own token. Completed parts stay.
        _conversionCancellation.Cancel();
        _signal.Release(_concurrency + 1);
    }

    private ConversionFailedException PartFailure(PlannedChapter chapter, PlannedPart part, Exception failure) =>
        new(
            ConversionStage.Export,
            $"Chapter {chapter.SpineIndex} ({chapter.ChapterOrdinal}) part {part.PartIndex + 1} of {part.PartCount} "
            + $"('{part.FileName}') failed: {failure.Message}",
            chapterSpineIndex: chapter.SpineIndex,
            partFileName: part.FileName);
}
