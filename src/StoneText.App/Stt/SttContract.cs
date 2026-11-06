namespace StoneText.App.Stt;

/// <summary>
/// The reason an STT operation failed, exactly five worker-domain categories; every failure is
/// visible and never reads as success. Cancellation is not a failure: it is its own outcome.
/// </summary>
public enum SttFailureCategory
{
    /// <summary>The chapter audio file is missing, empty, or cannot be decoded.</summary>
    AudioUnreadable,

    /// <summary>The request or its fields are invalid or unsupported; rejected, never translated.</summary>
    InvalidRequest,

    /// <summary>The transcription engine or its weights are unavailable on this machine.</summary>
    EngineUnavailable,

    /// <summary>The engine could not transcribe the audio; nothing is returned.</summary>
    TranscriptionFailed,

    /// <summary>A local filesystem operation outside the audio input failed.</summary>
    LocalOutput,
}

/// <summary>The transport-side failure kinds of the worker IPC, orthogonal to the worker's five
/// STT failure categories: a malformed worker response is a broken worker, not an STT outcome
/// the worker could classify.</summary>
public enum SttFailureKind
{
    /// <summary>The worker reported a worker-domain failure (carries a <see cref="SttFailureCategory"/>).</summary>
    WorkerReported,

    MalformedResponse,

    VersionMismatch,

    PrematureEof,

    WorkerExited,

    SpawnFailed,

    JobAssignmentFailed,
}

/// <summary>A visible STT failure at the worker seam; the message names the cause and carries
/// the worker's native reason. Package exception text never surfaces as the contract.</summary>
public sealed class SttFailedException(string message, SttFailureKind kind, SttFailureCategory? category = null) : Exception(message)
{
    public SttFailureKind Kind { get; } = kind;

    public SttFailureCategory? Category { get; } = category;
}
