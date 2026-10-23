using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The IPC contract against real fixture worker processes: JSON lines with correlation ids,
/// caller-owned files for bulk data, protocol-only stdout with drained stderr, and each failure
/// mode — malformed response, version mismatch, premature EOF, premature exit, cancellation —
/// surfacing as a typed visible failure that is never completion.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class WorkerIpcTests
{
    private static WorkerRunOptions Options(
        string mode, string scriptName = "fault_worker.py", string? outputDirectory = null)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory($"ipc-{mode}");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        return new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, scriptName),
            WorkerArguments = scriptName == "fault_worker.py" ? $"--mode {mode}" : "",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
            InputFile = Path.Combine(caseDirectory, "input.json"),
            OutputDirectory = outputDirectory ?? caseDirectory,
            ResultFile = Path.Combine(caseDirectory, "result.json"),
            ModelsRoot = caseDirectory,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
            ExitTimeout = TimeSpan.FromSeconds(30),
            CancelGracePeriod = TimeSpan.FromSeconds(20),
        };
    }

    private static AnalysisFailedException Failure(Action run)
    {
        var caught = Assert.Throws<AnalysisFailedException>(run);
        Assert.True(caught.Message.Length > 0, "a visible failure must carry a message");
        return caught;
    }

    [Fact]
    public void Ok_run_reports_done_drained_stderr_and_worker_exit()
    {
        WorkerRunOptions options = Options("ok");
        using var job = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(job);
        WorkerRunOutcome outcome = client.Run(options, CancellationToken.None);

        Assert.Equal("done", outcome.DoneEvent.Event);
        Assert.Equal(options.ResultFile, outcome.DoneEvent.Result);
        Assert.Matches("^[0-9a-f-]{36}$", outcome.CorrelationId);
        Assert.True(File.Exists(options.ResultFile));
        Assert.Contains(outcome.StdErrTail, line => line.Contains("fixture worker diagnostic: mode ok", StringComparison.Ordinal));
    }

    [Fact]
    public void Correlation_ids_are_distinct_per_run()
    {
        WorkerRunOptions firstOptions = Options("ok");
        using (var job = JobObject.CreateKillOnClose())
        {
            WorkerRunOutcome first = new BookNlpWorkerClient(job).Run(firstOptions, CancellationToken.None);
            WorkerRunOptions secondOptions = Options("ok");
            WorkerRunOutcome second = new BookNlpWorkerClient(job).Run(secondOptions, CancellationToken.None);
            Assert.NotEqual(first.CorrelationId, second.CorrelationId);
        }
    }

    [Fact]
    public void Malformed_response_is_a_visible_failure()
    {
        WorkerRunOptions options = Options("malformed");
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.MalformedResponse, failure.Kind);
        Assert.Contains("this is not json at all", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Protocol_version_mismatch_is_a_visible_failure()
    {
        WorkerRunOptions options = Options("wrong-version");
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.VersionMismatch, failure.Kind);
        Assert.Contains("version mismatch", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("99", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public void Premature_eof_without_any_event_is_a_visible_failure()
    {
        WorkerRunOptions options = Options("eof");
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.PrematureEof, failure.Kind);
        Assert.Contains("stdout closed", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public void Worker_exit_after_handshake_is_a_visible_failure()
    {
        WorkerRunOptions options = Options("exit-after-start");
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.PrematureEof, failure.Kind);
        Assert.Contains("exit code 3", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Graceful_cancel_yields_cancelled_failure_and_no_result()
    {
        WorkerRunOptions options = Options("slow-cancel");
        using var job = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(job);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        AnalysisFailedException failure = Failure(() => client.Run(options, cancellation.Token));

        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        Assert.False(File.Exists(options.ResultFile));
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public void Unresponsive_worker_is_terminated_on_cancel_with_no_late_result()
    {
        WorkerRunOptions options = Options("hang") with { CancelGracePeriod = TimeSpan.FromSeconds(3) };
        using var job = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(job);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        AnalysisFailedException failure = Failure(() => client.Run(options, cancellation.Token));

        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        Assert.False(File.Exists(options.ResultFile));
        int pid = client.CurrentWorkerProcessId;
        // The job terminated the unresponsive worker; it must be gone by now.
        System.Diagnostics.Process? worker = null;
        try
        {
            worker = System.Diagnostics.Process.GetProcessById(pid);
            worker.WaitForExit(10_000);
        }
        catch (ArgumentException)
        {
            // Already gone: the required outcome.
        }
        Assert.True(worker is null || worker.HasExited, "the terminated worker must not survive the job");
    }

    [Fact]
    public void Done_with_a_wrong_correlation_id_is_a_named_failure()
    {
        WorkerRunOptions options = Options("wrong-done-id");
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.MalformedResponse, failure.Kind);
        Assert.Contains("correlation mismatch", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not-", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Done_without_a_correlation_id_is_a_named_failure()
    {
        WorkerRunOptions options = Options("no-done-id");
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.MalformedResponse, failure.Kind);
        Assert.Contains("correlation mismatch", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("(none)", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Concurrent_runs_correlate_independently_and_reject_only_their_own_mismatch()
    {
        WorkerRunOutcome? goodOutcome = null;
        AnalysisFailedException? badFailure = null;
        var goodThread = new Thread(() =>
        {
            WorkerRunOptions options = Options("ok");
            using var job = JobObject.CreateKillOnClose();
            goodOutcome = new BookNlpWorkerClient(job).Run(options, CancellationToken.None);
        });
        var badThread = new Thread(() =>
        {
            WorkerRunOptions options = Options("wrong-done-id");
            using var job = JobObject.CreateKillOnClose();
            try
            {
                new BookNlpWorkerClient(job).Run(options, CancellationToken.None);
            }
            catch (AnalysisFailedException failure)
            {
                badFailure = failure;
            }
        });
        goodThread.Start();
        badThread.Start();
        goodThread.Join(TimeSpan.FromMinutes(3));
        badThread.Join(TimeSpan.FromMinutes(3));

        Assert.NotNull(goodOutcome);
        Assert.Matches("^[0-9a-f-]{36}$", goodOutcome!.CorrelationId);
        Assert.NotNull(badFailure);
        Assert.Equal(AnalysisFailureKind.MalformedResponse, badFailure!.Kind);
        Assert.Contains("not-", badFailure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Repeated_spawn_failures_stay_typed_and_leave_no_worker_process()
    {
        for (int attempt = 0; attempt < 25; attempt++)
        {
            WorkerRunOptions options = Options("ok");
            options = options with { PythonExecutable = Path.Combine(options.WorkingDirectory, "absent", "python.exe") };
            using var job = JobObject.CreateKillOnClose();
            var client = new BookNlpWorkerClient(job);
            AnalysisFailedException failure = Failure(() => client.Run(options, CancellationToken.None));

            Assert.Equal(AnalysisFailureKind.SpawnFailed, failure.Kind);
            Assert.Equal(0, client.CurrentWorkerProcessId);
        }
        // No half-started worker may linger after any failed spawn attempt.
        Assert.Empty(SpawnedFixturePythonProcesses());
    }

    private static System.Collections.Generic.IReadOnlyList<int> SpawnedFixturePythonProcesses()
    {
        var fixturePids = new System.Collections.Generic.List<int>();
        foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcessesByName("python"))
        {
            try
            {
                if (process.MainModule?.FileName?.Contains(WorkPaths.TestRunRoot, StringComparison.OrdinalIgnoreCase) == true)
                    fixturePids.Add(process.Id);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // A python this test user cannot inspect is not a fixture leftover.
            }
        }
        return fixturePids;
    }

    [Fact]
    public void Missing_interpreter_is_a_named_spawn_failure()
    {
        WorkerRunOptions options = Options("ok");
        options = options with { PythonExecutable = Path.Combine(options.WorkingDirectory, "absent", "python.exe") };
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.SpawnFailed, failure.Kind);
        Assert.Contains("absent", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Attribution_fixture_worker_normalizes_canned_output_over_real_ipc()
    {
        WorkerRunOptions options = Options(
            "attribution", scriptName: "attribution_worker.py",
            outputDirectory: Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", "booknlp_output"));
        File.WriteAllText(options.InputFile, AnalysisFixtures.InputJson());
        using var job = JobObject.CreateKillOnClose();
        WorkerRunOutcome outcome = new BookNlpWorkerClient(job).Run(options, CancellationToken.None);

        Assert.Equal("done", outcome.DoneEvent.Event);
        AnalysisResult result = AnalysisResult.FromJson(File.ReadAllText(options.ResultFile), options.ResultFile);
        Assert.Equal(
            [("0", "Tom", 2), ("1", "Anna", 2)],
            result.Characters.Select(character => (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public async Task Real_worker_sends_spawn_started_on_stdout_and_shuts_down_cleanly()
    {
        // The production worker redirects fd 1 to stderr before the analysis stack imports. The
        // protocol stream must pin the original stdout descriptor BEFORE that redirect, and the
        // spawn handshake must arrive on stdout before any request — otherwise the application
        // sees stdout EOF while the worker is still alive (observed live in the issue-17 smoke).
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("ipc-real-worker");
        Directory.CreateDirectory(caseDirectory);
        using var job = JobObject.CreateKillOnClose();
        WinProcess.StartedChild child = WinProcess.StartSuspended(
            python,
            $"-I -X utf8 \"{Path.Combine(scripts, "worker.py")}\"",
            caseDirectory,
            WinProcess.MergedEnvironment(new Dictionary<string, string>()),
            out WinProcess.ISuspendedChildResumer resume);
        using (child)
        {
            job.Assign(child.ProcessHandle);
            resume.Resume();

            using var stdout = new StreamReader(
                new FileStream(
                    new Microsoft.Win32.SafeHandles.SafeFileHandle(child.StdoutReadHandle, ownsHandle: false),
                    FileAccess.Read, 4096, isAsync: false),
                System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            string? line;
            try
            {
                line = await stdout.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
            }
            catch (TimeoutException)
            {
                child.Kill();
                Assert.Fail("the real worker sent no started handshake within 60s");
                return;
            }
            WorkerProtocol.WorkerEvent? started = line is null ? null : WorkerProtocol.Parse(line);
            Assert.NotNull(started);
            Assert.Equal(WorkerProtocol.Version, started!.Protocol);
            Assert.Equal("started", started.Event);

            child.WriteStdinLine(WorkerProtocol.ShutdownRequest("shutdown-check"));
            Assert.True(child.WaitForExit(30_000), "the real worker must exit after a shutdown request");
            Assert.Equal(0, child.ExitCode);
        }
    }
}
