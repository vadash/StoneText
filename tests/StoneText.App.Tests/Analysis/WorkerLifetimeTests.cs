using System.Diagnostics;
using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// Worker lifetime through the app-owned Job Object: kill-on-close releases an assigned child,
/// and killing the owning process mid-analysis leaves no orphan worker and no late committed
/// output. Graceful cancel is attempted first through the client.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class WorkerLifetimeTests
{
    [Fact]
    public void Job_disposal_kills_the_assigned_worker()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("job-close");
        var job = JobObject.CreateKillOnClose();
        Process worker;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = python,
                Arguments = $"-X utf8 \"{Path.Combine(scripts, "fault_worker.py")}\" --mode hang",
                WorkingDirectory = caseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            worker = Process.Start(start)!;
            job.Assign(worker.Handle);
        }
        catch
        {
            job.Dispose();
            throw;
        }

        try
        {
            worker.WaitForExit(5000);
            Assert.False(worker.HasExited, "worker died before the job closed");
        }
        finally
        {
            job.Dispose(); // kill-on-close: the last handle closing terminates the tree.
        }

        // Exit code after a kill-on-close termination is unspecified (the kernel does not
        // document it); the contract is that the assigned worker dies with the job.
        Assert.True(worker.WaitForExit(10_000), "assigned worker must die when the job closes");
    }

    [Fact]
    public async Task Killing_the_owner_mid_analysis_leaves_no_orphan_and_no_late_output()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        (string hostPath, string childDllPath) = WorkflowChildFixture.EnsureBuilt();
        string caseDirectory = WorkPaths.NewCaseDirectory("owner-kill");
        string resultFile = Path.Combine(caseDirectory, "result.json");
        string pidFile = Path.Combine(caseDirectory, "worker.pid");
        string stderrFile = Path.Combine(caseDirectory, "owner-error.txt");
        using var desktop = DesktopSession.Create();
        using var owner = desktop.Launch(
            hostPath,
            arguments: $"exec \"{childDllPath}\" own-worker \"{python}\" \"{Path.Combine(scripts, "fault_worker.py")}\" \"{resultFile}\" \"{pidFile}\" \"{stderrFile}\"",
            workingDirectory: caseDirectory);

        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (DateTime.UtcNow < deadline && !File.Exists(pidFile))
        {
            if (owner.Process.HasExited)
                Assert.Fail($"Owner exited early: {await owner.DrainStdErrAsync(TimeSpan.FromSeconds(2))}");
            Thread.Sleep(50);
        }
        Assert.True(File.Exists(pidFile), "owner never reported the worker pid");
        int workerPid = int.Parse(File.ReadAllText(pidFile), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Process.GetProcessById(workerPid) is { } alive && !alive.HasExited, "worker must be running mid-analysis");

        // Kill the owning application hard: exactly the UI-crash scenario.
        owner.Process.Kill(entireProcessTree: false);
        Assert.True(owner.Process.WaitForExit(10_000));

        // The kill-on-close job must take the worker with it.
        Process? orphan = null;
        try
        {
            orphan = Process.GetProcessById(workerPid);
            orphan.WaitForExit(10_000);
        }
        catch (ArgumentException)
        {
            // Already gone: the required outcome.
        }
        Assert.True(orphan is null || orphan.HasExited, "worker {workerPid} outlived its owner");

        // No late committed output: the slow-result worker would commit seconds after the kill.
        Thread.Sleep(7000);
        Assert.False(File.Exists(resultFile), "a killed analysis must never commit a late result");
    }

    [Fact]
    public void Assignment_failure_terminates_the_suspended_child_and_never_resumes_it()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("assign-failure");
        string resultFile = Path.Combine(caseDirectory, "result.json");
        // The client's job is disposed behind its back, so AssignProcessToJobObject fails on a
        // closed handle: the forced-assignment-failure path, with a real suspended child.
        var job = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(job);
        job.Dispose();

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => client.Run(new WorkerRunOptions
            {
                PythonExecutable = python,
                WorkerScript = Path.Combine(scripts, "fault_worker.py"),
                WorkerArguments = "--mode ok",
                WorkingDirectory = caseDirectory,
                ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = caseDirectory, ["TMP"] = caseDirectory },
                InputFile = Path.Combine(caseDirectory, "input.json"),
                OutputDirectory = caseDirectory,
                ResultFile = resultFile,
                ModelsRoot = caseDirectory,
            }, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.JobAssignmentFailed, failure.Kind);
        Assert.Contains("assign", failure.Message, StringComparison.OrdinalIgnoreCase);

        // The suspended child must be gone (terminated and reaped), not parked forever before
        // its first instruction, and no result may exist.
        int pid = client.CurrentWorkerProcessId;
        Assert.NotEqual(0, pid);
        Process? orphan = null;
        try
        {
            orphan = Process.GetProcessById(pid);
            orphan.WaitForExit(10_000);
        }
        catch (ArgumentException)
        {
            // Already gone: the required outcome.
        }
        Assert.True(orphan is null || orphan.HasExited, "the unassigned child must not survive the failed assignment");
        Assert.False(File.Exists(resultFile), "an unassigned child must never produce a result");
    }

    [Fact]
    public void Unresponsive_worker_under_cancel_is_job_terminated()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("cancel-kill");
        var job = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(job);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var options = new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "fault_worker.py"),
            WorkerArguments = "--mode hang",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = caseDirectory, ["TMP"] = caseDirectory },
            InputFile = Path.Combine(caseDirectory, "input.json"),
            OutputDirectory = caseDirectory,
            ResultFile = Path.Combine(caseDirectory, "result.json"),
            ModelsRoot = caseDirectory,
            CancelGracePeriod = TimeSpan.FromSeconds(2),
        };

        var failure = Assert.Throws<AnalysisFailedException>(() => client.Run(options, cancellation.Token));
        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        int pid = client.CurrentWorkerProcessId;
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(pid).WaitForExit(100));
    }

    [Fact]
    public void The_analysis_worker_runs_at_normal_priority()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-priority");
        using var job = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(job);
        using var cancellation = new CancellationTokenSource();
        var options = new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "fault_worker.py"),
            WorkerArguments = "--mode hang",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = caseDirectory, ["TMP"] = caseDirectory },
            InputFile = Path.Combine(caseDirectory, "input.json"),
            OutputDirectory = caseDirectory,
            ResultFile = Path.Combine(caseDirectory, "result.json"),
            ModelsRoot = caseDirectory,
            CancelGracePeriod = TimeSpan.FromSeconds(2),
        };

        Exception? outcome = null;
        var run = new Thread(() =>
        {
            try
            {
                client.Run(options, cancellation.Token);
            }
            catch (Exception ex)
            {
                outcome = ex;
            }
        });
        run.Start();

        // The analysis worker is the app's own work: it keeps the normal class and level, so a
        // low-class launch path must not leak into it.
        int pid = ProcessObservation.WaitForPid(() => client.CurrentWorkerProcessId, TimeSpan.FromSeconds(30));
        Assert.NotEqual(0, pid);
        (uint cpuClass, int ioLevel) = ProcessObservation.Read(pid);
        Assert.Equal(ProcessObservation.NormalPriorityClass, cpuClass);
        Assert.Equal(ProcessObservation.IoNormal, ioLevel);

        cancellation.Cancel();
        Assert.True(run.Join(TimeSpan.FromSeconds(30)), "the cancelled analysis must finish");
        var failure = Assert.IsType<AnalysisFailedException>(outcome);
        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(pid).WaitForExit(100));
    }
}
