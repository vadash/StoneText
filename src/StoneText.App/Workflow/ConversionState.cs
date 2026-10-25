using StoneText.App.Edge;

namespace StoneText.App.Workflow;

/// <summary>The stage a conversion failure belongs to: planning the text, freezing the checkpoint,
/// or synthesizing speech. Every failure names exactly one.</summary>
public enum ConversionStage
{
    Chunking,
    Checkpoint,
    Synthesis,
}

/// <summary>The lifecycle phase of a book conversion. The snapshot and recovery files are the
/// durable truth; this phase is the live view over it.</summary>
public enum ConversionPhase
{
    /// <summary>No conversion attempt has run for the current import.</summary>
    Idle,

    /// <summary>The checkpoint is frozen and chunks are being synthesized.</summary>
    Synthesizing,

    /// <summary>Every planned chunk committed; the unfinished conversion stays locked.</summary>
    SynthesisComplete,

    /// <summary>The attempt failed visibly; the failure names its stage and chunk.</summary>
    Failed,

    /// <summary>The attempt was cancelled; committed chunks are kept.</summary>
    Cancelled,
}

/// <summary>One progress report of a conversion run; the counters are chunk counts.</summary>
public sealed record ConversionProgress(string Stage, int CompletedChunks, int TotalChunks);

/// <summary>One visible conversion failure: the stage, the failing chunk when one is known, and
/// the user-visible reason.</summary>
public sealed record ConversionFailure(
    ConversionStage Stage,
    string StageLabel,
    int? ChunkIndex,
    string? ChunkId,
    string? Role,
    string? Reason);

/// <summary>The current conversion state the UI renders: the phase with its user-visible stage
/// label, chunk progress, the concurrency the run requested and actually used, and the failure
/// when the attempt failed.</summary>
public sealed record ConversionStatus(
    ConversionPhase Phase,
    ConversionStage? Stage,
    string StageLabel,
    int CompletedChunks,
    int TotalChunks,
    int RequestedConcurrency,
    int EffectiveConcurrency,
    bool ConcurrencyCapped,
    ConversionFailure? Failure,
    string? SnapshotPath);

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
        bool isMismatch = false)
        : base(reason)
    {
        Stage = stage;
        ChunkIndex = chunkIndex;
        ChunkId = chunkId;
        Role = role;
        Category = category;
        IsMismatch = isMismatch;
    }

    public ConversionStage Stage { get; }

    public int? ChunkIndex { get; }

    public string? ChunkId { get; }

    public string? Role { get; }

    public string? Reason => Message;

    public TtsFailureCategory? Category { get; }

    /// <summary>True when the run stopped because the synthesis profile changed mid-conversion.</summary>
    public bool IsMismatch { get; }
}

/// <summary>
/// A discard of unfinished conversion work that could not complete. The work tree is still
/// present, so the unfinished conversion remains offered and still blocks another book.
/// </summary>
public sealed class ConversionRecoveryException : Exception
{
    public ConversionRecoveryException(string message)
        : base(message)
    {
    }

    public ConversionRecoveryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
