using System.Globalization;
using System.Text.Json;
using Serilog.Events;
using StoneText.App.Analysis;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.WorkerClient;
using Xunit;

namespace StoneText.App.Tests.Logging;

/// <summary>
/// The worker lifecycle in the log: the BookNLP analysis worker and the resident worker announce
/// their spawn and their stop at Information, while the shared machine keeps its machine-level
/// spawn and exit at Debug. A successful worker's stderr tail is one Debug line; a failed
/// worker's tail appears only inside the typed failure that owns it.
/// </summary>
public sealed class WorkerLoggingTests
{
    private const int Protocol = 1;

    private static string Line(
        int protocol, string? id, string @event,
        string? message = null, string? result = null, int? percent = null, string? stage = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = protocol,
            ["id"] = id,
            ["event"] = @event,
            ["message"] = message,
            ["result"] = result,
            ["percent"] = percent,
            ["stage"] = stage,
        });

    private static string? CorrelationIdOf(string requestLine) =>
        JsonDocument.Parse(requestLine).RootElement.GetProperty("id").GetString();

    private static WorkerRunOptions Options(string label)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"worker-logging-{label}");
        return new WorkerRunOptions
        {
            PythonExecutable = "python",
            WorkerScript = "worker.py",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string>(),
            InputFile = Path.Combine(caseDirectory, "input.json"),
            OutputDirectory = caseDirectory,
            ResultFile = Path.Combine(caseDirectory, "result.json"),
            ModelsRoot = caseDirectory,
            HandshakeTimeout = TimeSpan.FromSeconds(5),
            TotalTimeout = TimeSpan.FromSeconds(30),
            ExitTimeout = TimeSpan.FromSeconds(5),
            CancelGracePeriod = TimeSpan.FromSeconds(5),
        };
    }

    private static void ScriptStarted(ScriptedWorkerTransport transport, Action<ScriptedWorkerChild, string> onRequest)
    {
        transport.OnStart = child =>
        {
            child.OnStdinLine = request => onRequest(child, request);
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
        };
    }

    private static ResidentWorkerClient ResidentClient(ScriptedWorkerTransport transport, string workingDirectory) =>
        new(
            transport,
            new ResidentLaunchOptions
            {
                PythonExecutable = "python",
                WorkerScript = "worker.py",
                WorkingDirectory = workingDirectory,
            },
            Protocol,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(30));

    private static string Request(string id) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = Protocol,
            ["id"] = id,
            ["op"] = "synthesize",
        });

    [Fact]
    public void A_successful_booknlp_run_logs_information_spawn_exit_and_one_debug_tail()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options("booknlp-success");
        ScriptStarted(transport, (child, request) =>
        {
            child.Stderr.Enqueue("BookNLP warning: slow model load");
            Assert.True(SpinWait.SpinUntil(() => child.Stderr.Drained, 5_000), "the stderr drain must run");
            File.WriteAllText(options.ResultFile, "{}");
            child.Stdout.Enqueue(
                Line(Protocol, CorrelationIdOf(request), "done", result: options.ResultFile),
                () => child.Exit(0));
        });
        using var logs = new LogCapture();

        new BookNlpWorkerClient(transport).Run(options, CancellationToken.None);

        LogEvent spawn = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "WorkerEvent") == "spawn");
        Assert.Equal(4242, Number(spawn, "ProcessId"));
        Assert.Equal("worker.py", Text(spawn, "WorkerScript"));
        Assert.Equal(options.WorkingDirectory, Text(spawn, "WorkingDirectory"));

        LogEvent exit = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "WorkerEvent") == "exit");
        Assert.Equal(4242, Number(exit, "ProcessId"));
        Assert.Equal("succeeded", Text(exit, "Outcome"));
        Assert.True(Number(exit, "ElapsedMs") >= 0);

        LogEvent machineSpawn = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "WorkerEvent") == "spawn");
        Assert.Equal(4242, Number(machineSpawn, "ProcessId"));
        Assert.Equal("python", Text(machineSpawn, "Executable"));
        Assert.Contains("worker.py", Text(machineSpawn, "Arguments"), StringComparison.Ordinal);
        Assert.Equal(options.WorkingDirectory, Text(machineSpawn, "WorkingDirectory"));

        LogEvent machineExit = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "WorkerEvent") == "exit");
        Assert.Equal(0, Number(machineExit, "ExitCode"));
        Assert.True(Number(machineExit, "ElapsedMs") >= 0);

        LogEvent tail = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "WorkerEvent") == "stderr-tail");
        Assert.Contains("BookNLP warning: slow model load", tail.RenderMessage(), StringComparison.Ordinal);

        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void A_failed_booknlp_run_keeps_its_stderr_tail_once_in_the_typed_failure()
    {
        var transport = new ScriptedWorkerTransport();
        WorkerRunOptions options = Options("booknlp-failure");
        ScriptStarted(transport, (child, _) =>
        {
            child.Stderr.Enqueue("Traceback (most recent call last):");
            child.Stderr.Enqueue("BookNLP crashed: bad model");
            Assert.True(SpinWait.SpinUntil(() => child.Stderr.Drained, 5_000), "the stderr drain must run");
            child.Stdout.Enqueue(Line(Protocol, null, "error", message: "model load failed"));
        });
        using var logs = new LogCapture();

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => new BookNlpWorkerClient(transport).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(
            "Worker reported an analysis failure: model load failed. "
            + "Worker stderr tail: Traceback (most recent call last): | BookNLP crashed: bad model",
            failure.Message);
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "WorkerEvent") == "stderr-tail");
        Assert.DoesNotContain(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "Outcome") == "succeeded");
        Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "WorkerEvent") == "exit" && Text(logEvent, "Outcome") == "failed");
        Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "WorkerEvent") == "exit");
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    [Fact]
    public void A_resident_round_logs_information_spawn_stop_and_one_debug_stderr_tail()
    {
        var transport = new ScriptedWorkerTransport();
        transport.OnStart = child =>
        {
            child.Stdout.Enqueue(Line(Protocol, null, "started"));
            child.OnStdinLine = request =>
            {
                child.Stderr.Enqueue("Resident warning: voice cache miss");
                Assert.True(SpinWait.SpinUntil(() => child.Stderr.Drained, 5_000), "the stderr drain must run");
                child.Stdout.Enqueue(Line(Protocol, CorrelationIdOf(request), "done"));
            };
        };
        string workingDirectory = WorkPaths.NewCaseDirectory("worker-logging-resident");
        using var logs = new LogCapture();
        using ResidentWorkerClient client = ResidentClient(transport, workingDirectory);

        client.Send(Request("round-1"), "round-1", null, CancellationToken.None);

        LogEvent spawn = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "WorkerEvent") == "spawn");
        Assert.Equal(4242, Number(spawn, "ProcessId"));
        Assert.Equal("python", Text(spawn, "Executable"));
        Assert.Contains("worker.py", Text(spawn, "Arguments"), StringComparison.Ordinal);
        Assert.Equal(workingDirectory, Text(spawn, "WorkingDirectory"));

        LogEvent tail = Assert.Single(
            logs.AtLevel(LogEventLevel.Debug),
            logEvent => Text(logEvent, "WorkerEvent") == "stderr-tail");
        Assert.Contains("Resident warning: voice cache miss", tail.RenderMessage(), StringComparison.Ordinal);

        client.Dispose();

        LogEvent stop = Assert.Single(
            logs.AtLevel(LogEventLevel.Information),
            logEvent => Text(logEvent, "WorkerEvent") == "stop");
        Assert.Equal(4242, Number(stop, "ProcessId"));
        Assert.True(Number(stop, "ElapsedMs") >= 0);
        Assert.Empty(logs.AtLevel(LogEventLevel.Error));
    }

    private sealed record ResidentLaunchOptions : WorkerLaunchOptions;

    private static string? Text(LogEvent logEvent, string property) =>
        logEvent.Properties.TryGetValue(property, out LogEventPropertyValue? value)
            && value is ScalarValue { Value: not null } scalar
            ? Convert.ToString(scalar.Value, CultureInfo.InvariantCulture)
            : null;

    private static int? Number(LogEvent logEvent, string property) =>
        int.TryParse(Text(logEvent, property), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : null;
}
