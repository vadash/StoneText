namespace StoneText.App.WorkerClient;

/// <summary>
/// What the protocol machine needs from the process world: a suspended start that can fail as a
/// refused spawn, a job-assignment step that can fail before the child ever runs, and a child
/// handle carrying the three pipes and the process lifetime. Job ownership stays with the
/// transport; the machine only asks it to assign and terminate.
/// </summary>
internal interface IWorkerTransport
{
    /// <summary>Starts the worker suspended with redirected pipes; throws when the spawn fails.</summary>
    IWorkerChild StartSuspended(WorkerLaunch launch);

    /// <summary>Associates the suspended child with the caller's kill-on-close job; throws when the assignment fails.</summary>
    void AssignToJob(IntPtr processHandle);

    /// <summary>Bulk terminate for the deadline, mismatch, and cancel-fallback paths.</summary>
    void TerminateJob();
}

/// <summary>One started worker: three pipes plus the process lifetime the machine drives.</summary>
internal interface IWorkerChild : IDisposable
{
    int ProcessId { get; }

    /// <summary>The raw process handle, for the transport's job assignment.</summary>
    IntPtr ProcessHandle { get; }

    /// <summary>The suspended start: Resume lets child code run, Dispose releases the suspension
    /// handle without ever resuming (a child must never run outside its job).</summary>
    IWorkerSuspension Suspension { get; }

    /// <summary>Writes one protocol line to the child's stdin; the child sees a newline.</summary>
    void WriteStdinLine(string line);

    /// <summary>The protocol-only stdout stream; the machine owns the line reading.</summary>
    Stream Stdout { get; }

    /// <summary>The diagnostics stream; the machine drains it to a bounded tail.</summary>
    Stream Stderr { get; }

    bool WaitForExit(int milliseconds);

    int ExitCode { get; }

    void Kill();
}

internal interface IWorkerSuspension : IDisposable
{
    /// <summary>Resumes the suspended child; call only after the job assignment succeeded.</summary>
    void Resume();
}

/// <summary>One worker launch: the executable, its command line, working directory, and the
/// environment overrides the transport merges over the parent's environment.</summary>
internal sealed record WorkerLaunch(
    string Executable,
    string Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> EnvironmentOverrides);
