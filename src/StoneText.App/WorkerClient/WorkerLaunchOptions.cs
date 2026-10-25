namespace StoneText.App.WorkerClient;

/// <summary>The launch facts every worker client shares: the interpreter, the worker script and
/// its extra arguments, the working directory, and the child environment. The per-provider
/// options records derive this and add their own request shape.</summary>
public abstract record WorkerLaunchOptions
{
    public required string PythonExecutable { get; init; }

    public required string WorkerScript { get; init; }

    public string WorkerArguments { get; init; } = "";

    public required string WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string> ChildEnvironment { get; init; } =
        new Dictionary<string, string>();
}

/// <summary>The launch and cancel choke points both adapters share: the isolated interpreter
/// arguments, the options-to-run mapping onto the protocol machine, and the raced-commit
/// discard after a cancel. Facts one provider owns alone stay in its adapter.</summary>
internal static class WorkerClientLaunch
{
    /// <summary>Builds the interpreter arguments for one worker launch.
    /// <para>-B: never write bytecode beside the bundled worker or its vendored packages. This
    /// must be the flag, not an environment variable: -I implies -E, so the child ignores
    /// PYTHONDONTWRITEBYTECODE and a first run would otherwise leave __pycache__ directories in
    /// the application folder.</para>
    /// <para>-I: isolated mode on top of the bundle's ._pth — no user site, no PYTHONPATH,
    /// no PYTHONHOME, no ambient machine state reaches the worker even if a ._pth line is later
    /// edited wrong.</para></summary>
    public static string Arguments(WorkerLaunchOptions launch) =>
        $"-B -I -X utf8 \"{launch.WorkerScript}\" {launch.WorkerArguments}".TrimEnd();

    /// <summary>Maps the shared launch facts plus one conversation's request onto the protocol
    /// machine's run. The four deadlines stay with the caller's options record, so the machine
    /// defaults remain the only home of the default deadlines.</summary>
    public static WorkerClientRun Run(
        WorkerLaunchOptions launch,
        int protocolVersion,
        string requestLine,
        string cancelLine,
        string correlationId,
        string? committedResultFile,
        Action<int, string>? progress,
        Action<int>? processStarted) => new()
        {
            Executable = launch.PythonExecutable,
            Arguments = Arguments(launch),
            WorkingDirectory = launch.WorkingDirectory,
            EnvironmentOverrides = launch.ChildEnvironment,
            RequestLine = requestLine,
            CancelLine = cancelLine,
            CorrelationId = correlationId,
            ExpectedProtocol = protocolVersion,
            CommittedResultFile = committedResultFile,
            Progress = progress,
            ProcessStarted = processStarted,
        };

    /// <summary>Deletes a worker-committed result file after a cancel; best effort by design —
    /// the cancel outcome itself must not depend on the delete succeeding.</summary>
    public static void DiscardCommittedResult(string? resultFile)
    {
        if (resultFile is null)
            return;
        try
        {
            if (File.Exists(resultFile))
                File.Delete(resultFile);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
