using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>The stage a conversion failure belongs to: planning the text, freezing the checkpoint,
/// synthesizing speech, exporting chapter parts, finalizing the exported book, or removing the
/// conversion's owned work tree. Every failure names exactly one.</summary>
public enum ConversionStage
{
    Chunking,
    Checkpoint,
    Synthesis,
    Export,
    Finalize,

    /// <summary>Removing the conversion's owned temporary work tree after finalization.</summary>
    Cleanup,
}

/// <summary>The lifecycle phase of a book conversion. The snapshot and recovery files are the
/// durable truth; this phase is the live view over it.</summary>
public enum ConversionPhase
{
    /// <summary>No conversion attempt has run for the current import.</summary>
    Idle,

    /// <summary>The checkpoint is frozen and chunks are being synthesized.</summary>
    Synthesizing,

    /// <summary>Synthesis finished and chapter parts are still being exported.</summary>
    Exporting,

    /// <summary>Every planned part committed and both metadata copies are being written.</summary>
    Finalizing,

    /// <summary>Every output and both metadata copies are committed, but cleanup is still pending,
    /// so the conversion is still unfinished.</summary>
    Finalized,

    /// <summary>Every output and both metadata copies are committed and the work tree is being
    /// removed.</summary>
    Cleaning,

    /// <summary>Finalization is complete and permanently recorded, but the work tree could not be
    /// removed; the conversion is still unfinished and still blocks a new book.</summary>
    CleanupPending,

    /// <summary>The work tree is gone; only the final audio and both metadata copies remain.</summary>
    Completed,

    /// <summary>The attempt failed visibly; the failure names its stage and chunk.</summary>
    Failed,

    /// <summary>The attempt was cancelled; committed chunks are kept.</summary>
    Cancelled,
}

/// <summary>
/// The durable finalization state of one conversion, as the recovery record holds it: no metadata
/// was attempted, an attempt is recorded but not both copies committed, or both copies are
/// committed. A finalized conversion is still unfinished, because cleanup has not run.
/// </summary>
public enum ConversionFinalizeState
{
    /// <summary>No finalization attempt was recorded; the metadata copies were never written.</summary>
    None,

    /// <summary>A finalization attempt is recorded but at least one copy is not committed yet.</summary>
    Pending,

    /// <summary>Both metadata copies are committed; only cleanup (#26) remains.</summary>
    Finalized,
}

/// <summary>One progress report of a conversion run; chunk and part counters are reported together
/// because export overlaps synthesis.</summary>
public sealed record ConversionProgress(
    string Stage, int CompletedChunks, int TotalChunks, int CompletedParts = 0, int TotalParts = 0);

/// <summary>One visible conversion failure: the stage, the failing chunk when one is known, and
/// the user-visible reason.</summary>
public sealed record ConversionFailure(
    ConversionStage Stage,
    string StageLabel,
    int? ChunkIndex,
    string? ChunkId,
    string? Role,
    string? Reason,
    int? ChapterSpineIndex = null,
    string? PartFileName = null);

/// <summary>The current conversion state the UI renders: the phase with its user-visible stage
/// label, chunk progress, the concurrency the run requested and actually used, and the failure
/// when the attempt failed. The fallback share is the number of chunks a role's reserved fallback
/// voice actually voiced, plus the roles those chunks belong to, so the substitution a run made
/// stays visible after the work tree is gone.</summary>
public sealed record ConversionStatus(
    ConversionPhase Phase,
    ConversionStage? Stage,
    string StageLabel,
    int CompletedChunks,
    int TotalChunks,
    int CompletedParts,
    int TotalParts,
    int RequestedConcurrency,
    int EffectiveConcurrency,
    bool ConcurrencyCapped,
    ConversionFailure? Failure,
    int FallbackChunks,
    IReadOnlyList<string> FallbackRoles);

/// <summary>A typed visible conversion failure at the workflow seam. The reason names what went
/// wrong without exposing package text, and the stage plus chunk identify where it happened.</summary>
public sealed class ConversionFailedException : Exception
{
    public ConversionFailedException(
        ConversionStage stage,
        string reason,
        int? chunkIndex = null,
        string? chunkId = null,
        string? role = null,
        TtsFailureCategory? category = null,
        bool isMismatch = false,
        int? chapterSpineIndex = null,
        string? partFileName = null)
        : base(reason)
    {
        Stage = stage;
        ChunkIndex = chunkIndex;
        ChunkId = chunkId;
        Role = role;
        Category = category;
        IsMismatch = isMismatch;
        ChapterSpineIndex = chapterSpineIndex;
        PartFileName = partFileName;
    }

    public ConversionStage Stage { get; }

    public int? ChunkIndex { get; }

    public string? ChunkId { get; }

    public string? Role { get; }

    public string? Reason => Message;

    public TtsFailureCategory? Category { get; }

    /// <summary>True when the run stopped because the synthesis profile changed mid-conversion.</summary>
    public bool IsMismatch { get; }

    /// <summary>The source chapter of a failed export part, when one is known.</summary>
    public int? ChapterSpineIndex { get; }

    /// <summary>The planned file name of a failed export part, when one is known.</summary>
    public string? PartFileName { get; }
}

/// <summary>
/// A cleanup or discard of a conversion's owned work tree that could not complete. The work tree
/// is still present, so the unfinished conversion remains offered and still blocks another book.
/// </summary>
public sealed class ConversionCleanupException : Exception
{
    public ConversionCleanupException(string message)
        : base(message)
    {
    }

    public ConversionCleanupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
