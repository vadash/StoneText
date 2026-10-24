namespace StoneText.App.WorkerClient;

/// <summary>One protocol conversation with one worker process: the launch, the request and cancel
/// lines, the correlation id, the caller-owned result file, the four deadlines, and the progress
/// and process-id callbacks. This type is the single home of the deadline defaults.</summary>
internal sealed record WorkerClientRun
{
    public required string Executable { get; init; }

    public required string Arguments { get; init; }

    public required string WorkingDirectory { get; init; }

    public required IReadOnlyDictionary<string, string> EnvironmentOverrides { get; init; }

    /// <summary>The one request line, written after the handshake; its correlation id must equal <see cref="CorrelationId"/>.</summary>
    public required string RequestLine { get; init; }

    /// <summary>Written once when the caller cancels, before the grace window starts.</summary>
    public required string CancelLine { get; init; }

    /// <summary>The client-issued correlation id a done event must carry to count as completion.</summary>
    public required string CorrelationId { get; init; }

    /// <summary>The protocol version this client speaks; a line announcing a different version
    /// stops the run as a protocol mismatch.</summary>
    public required int ExpectedProtocol { get; init; }

    /// <summary>The caller-owned file the worker commits atomically on success: verified after
    /// done and discarded after a cancel. Null for runs without a file result.</summary>
    public string? CommittedResultFile { get; init; }

    public static readonly TimeSpan DefaultHandshakeTimeout = TimeSpan.FromSeconds(120);

    public static readonly TimeSpan DefaultTotalTimeout = TimeSpan.FromHours(4);

    public static readonly TimeSpan DefaultExitTimeout = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan DefaultCancelGracePeriod = TimeSpan.FromSeconds(30);

    public TimeSpan HandshakeTimeout { get; init; } = DefaultHandshakeTimeout;

    public TimeSpan TotalTimeout { get; init; } = DefaultTotalTimeout;

    public TimeSpan ExitTimeout { get; init; } = DefaultExitTimeout;

    public TimeSpan CancelGracePeriod { get; init; } = DefaultCancelGracePeriod;

    /// <summary>Optional receiver of coarse worker phase updates (percent 0-100, stage label).</summary>
    public Action<int, string>? Progress { get; init; }

    /// <summary>Observes the started worker's pid the moment its spawn succeeded, before the job
    /// assignment can still fail the run.</summary>
    public Action<int>? ProcessStarted { get; init; }
}

/// <summary>A completed run as the public adapters surface it: the done event typed by the
/// adapter's own wire types, the correlation id it carried, and the drained stderr tail. Both
/// public client outcomes derive this; consumers only read.</summary>
public abstract record WorkerRunOutcome<TDoneEvent>(
    string CorrelationId,
    TDoneEvent DoneEvent,
    IReadOnlyList<string> StdErrTail);

/// <summary>A completed run: the done event, the correlation id it carried, the raw done line,
/// and the drained stderr tail. The raw line lets an adapter whose done event carries fields
/// beyond the common shape re-parse it with its own wire types.</summary>
internal sealed record WorkerClientDone(
    string CorrelationId,
    WorkerLine DoneEvent,
    string DoneLine,
    IReadOnlyList<string> StdErrTail);
