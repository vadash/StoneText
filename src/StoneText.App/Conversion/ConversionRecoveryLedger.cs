using StoneText.App.Persistence;

namespace StoneText.App.Conversion;

/// <summary>
/// The one writer of <c>recovery.json</c>. Synthesis and export commit concurrently, so both go
/// through this ledger's single lock: a chunk entry is added only after its audio and record are
/// in place, a part entry only after its final file is validated, and a flush rewrites the whole
/// document atomically. Chunk commits are batched in memory and flushed with the next part,
/// phase, failure, finalization, or explicit write, so the per-chunk record files stay the durable
/// journal while a run avoids rewriting recovery.json on every chunk. A failed part write rolls
/// back its in-memory entry, so a caller that deletes the file it just moved never leaves a
/// record without content. The phase advances forward only: synthesis, then export, then
/// finalization. The phase and the finalization state are written by the same document rewrite,
/// so a reader never sees one without the other.
/// </summary>
internal sealed class ConversionRecoveryLedger
{
    public const string TtsPhase = "tts";

    public const string ExportPhase = "export";

    public const string FinalizePhase = "finalize";

    private const int SchemaVersion = 1;

    private readonly object _lock = new();
    private readonly string _path;
    private readonly string _conversionId;
    private readonly string _snapshotSha256;
    private readonly List<RecoveryChunk> _chunks = [];
    private readonly List<RecoveryChunk> _pendingChunks = [];
    private readonly List<RecoveryPart> _parts = [];
    private string _phase;
    private RecoveryFinalization? _finalization;

    /// <summary>
    /// Writes the unfinished-conversion record before a run exists, without overwriting any file
    /// already at the path. This is the same writer that later records chunks and parts, so the
    /// document shape has one owner.
    /// </summary>
    public static void WriteInitial(string path, string conversionId, string snapshotSha256) =>
        AtomicFile.WriteAllBytesAtomic(
            path,
            ConversionJson.SerializeToUtf8(
                new RecoveryDocument(SchemaVersion, conversionId, snapshotSha256, TtsPhase, null, [], [])),
            overwrite: false);

    public ConversionRecoveryLedger(
        string path,
        string conversionId,
        string snapshotSha256,
        IEnumerable<RecoveryChunk>? chunks = null,
        IEnumerable<RecoveryPart>? parts = null,
        string? phase = null,
        RecoveryFinalization? finalization = null)
    {
        _path = path;
        _conversionId = conversionId;
        _snapshotSha256 = snapshotSha256;
        _phase = phase ?? TtsPhase;
        _finalization = finalization;
        if (chunks is not null)
            _chunks.AddRange(chunks);
        if (parts is not null)
            _parts.AddRange(parts);
    }

    public string Path => _path;

    public string ConversionId => _conversionId;

    public IReadOnlyList<RecoveryChunk> Chunks
    {
        get
        {
            lock (_lock)
                return [.. _chunks.OrderBy(entry => entry.ChunkIndex)];
        }
    }

    public IReadOnlyList<RecoveryPart> Parts
    {
        get
        {
            lock (_lock)
                return [.. _parts.OrderBy(entry => entry.FileName, StringComparer.Ordinal)];
        }
    }

    /// <summary>
    /// The durable finalization outcome as last recorded, or null before the first attempt. A
    /// resumed finalization keeps the recorded content hash only as record-keeping; whether an
    /// existing metadata copy is this conversion's own is decided by the conversion id inside the
    /// parsed document, not by that hash.
    /// </summary>
    public RecoveryFinalization? Finalization
    {
        get
        {
            lock (_lock)
                return _finalization;
        }
    }

    public void CommitChunk(RecoveryChunk entry)
    {
        lock (_lock)
        {
            _chunks.Add(entry);
            _pendingChunks.Add(entry);
        }
    }

    /// <summary>
    /// Replaces the recorded entry of one chunk with its audited replacement take, so the
    /// recovery record never carries two takes of one chunk and the next flush writes only the
    /// take that survived verification.
    /// </summary>
    public void ReplaceChunk(RecoveryChunk entry)
    {
        lock (_lock)
        {
            int index = _chunks.FindIndex(candidate => candidate.ChunkIndex == entry.ChunkIndex);
            if (index < 0)
            {
                _chunks.Add(entry);
                _pendingChunks.Add(entry);
                return;
            }
            _chunks[index] = entry;
            int pending = _pendingChunks.FindIndex(candidate => candidate.ChunkIndex == entry.ChunkIndex);
            if (pending >= 0)
                _pendingChunks[pending] = entry;
            else
                _pendingChunks.Add(entry);
        }
    }

    public void CommitPart(RecoveryPart entry)
    {
        lock (_lock)
        {
            _parts.Add(entry);
            try
            {
                WriteLocked(failure: null);
            }
            catch
            {
                _parts.Remove(entry);
                throw;
            }
        }
    }

    /// <summary>
    /// Rewrites the current entries with no failure recorded. Resume validation calls this before a
    /// run starts, after it has dropped every entry whose audio failed re-validation.
    /// </summary>
    public void Write()
    {
        lock (_lock)
            WriteLocked(failure: null);
    }

    /// <summary>Drops one recorded part after its file failed re-validation; the export regenerates it.</summary>
    public void RemovePart(string fileName)
    {
        lock (_lock)
        {
            int index = _parts.FindIndex(entry => string.Equals(entry.FileName, fileName, StringComparison.Ordinal));
            if (index < 0)
            {
                if (_pendingChunks.Count > 0)
                    WriteLocked(failure: null);
                return;
            }
            RecoveryPart removed = _parts[index];
            _parts.RemoveAt(index);
            try
            {
                WriteLocked(failure: null);
            }
            catch
            {
                _parts.Insert(index, removed);
                throw;
            }
        }
    }

    /// <summary>
    /// Records the terminal outcome. A write failure never replaces the failure being reported;
    /// the caller uses this only on paths that are already ending the attempt.
    /// </summary>
    public void WriteFailureBestEffort(RecoveryFailure? failure)
    {
        try
        {
            lock (_lock)
                WriteLocked(failure);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Advances the phase from synthesis to export and persists it before any part work starts.
    /// A record that already passed this phase is left untouched, which keeps a resume from moving
    /// a finalized record backwards.
    /// </summary>
    public void BeginExport()
    {
        lock (_lock)
        {
            bool advances = string.Equals(_phase, TtsPhase, StringComparison.Ordinal);
            if (!advances && _pendingChunks.Count == 0)
                return;
            if (advances)
                _phase = ExportPhase;
            try
            {
                WriteLocked(failure: null);
            }
            catch
            {
                if (advances)
                    _phase = TtsPhase;
                throw;
            }
        }
    }

    /// <summary>
    /// Records the finalization outcome and moves the phase to finalization. Finalization writes
    /// one copy at a time, so each outcome is durable before the next attempt.
    /// </summary>
    public void RecordFinalization(RecoveryFinalization state)
    {
        lock (_lock)
        {
            string previousPhase = _phase;
            RecoveryFinalization? previous = _finalization;
            _phase = FinalizePhase;
            _finalization = state;
            try
            {
                WriteLocked(failure: null);
            }
            catch
            {
                _phase = previousPhase;
                _finalization = previous;
                throw;
            }
        }
    }

    private void WriteLocked(RecoveryFailure? failure)
    {
        var document = new RecoveryDocument(
            SchemaVersion,
            _conversionId,
            _snapshotSha256,
            _phase,
            failure,
            [.. _chunks.OrderBy(entry => entry.ChunkIndex)],
            [.. _parts.OrderBy(entry => entry.FileName, StringComparer.Ordinal)],
            _finalization);
        AtomicFile.WriteAllBytesAtomic(_path, ConversionJson.SerializeToUtf8(document), overwrite: true);
        _pendingChunks.Clear();
    }
}
