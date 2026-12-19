using System.Diagnostics;
using System.Globalization;
using StoneText.App.Audio;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The tool runner's pipe drain after the child exits: a grandchild that inherited the pipe keeps
/// it open past the bounded drain wait, so the runner terminates the job, fails with a typed error
/// naming the exit code and drain timeout, and leaves no surviving process holding the pipe.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class ToolProcessDrainTests
{
    [Fact]
    public void A_surviving_grandchild_holding_stdout_times_out_the_drain_and_is_terminated()
    {
        (string python, _) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("tool-drain");
        string pidFile = Path.Combine(caseDirectory, "grandchild.pid");
        string script = Path.Combine(caseDirectory, "spawn.py");
        File.WriteAllText(
            script,
            """
            import subprocess, sys
            from pathlib import Path
            child = subprocess.Popen(
                [sys.executable, "-c", "import time; time.sleep(30)"],
                close_fds=False)
            Path(sys.argv[1]).write_text(str(child.pid), encoding="ascii")
            """);
        using var process = new ToolProcess(TimeSpan.FromMilliseconds(250));
        var elapsed = Stopwatch.StartNew();

        OpusEncodingException failure = Assert.Throws<OpusEncodingException>(() => process.Run(
            python,
            [script, pidFile],
            caseDirectory,
            TimeSpan.FromSeconds(20),
            CancellationToken.None));

        elapsed.Stop();
        Assert.Contains("exit", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("drain", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            elapsed.Elapsed < TimeSpan.FromSeconds(20),
            $"The drain failure took {elapsed.Elapsed.TotalSeconds:0.0} s.");
        Assert.True(File.Exists(pidFile), "The fixture never recorded the grandchild pid.");
        int grandchildPid = int.Parse(
            File.ReadAllText(pidFile).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
        using Process? grandchild = TryOpenProcess(grandchildPid);
        if (grandchild is not null)
            Assert.True(
                grandchild.WaitForExit(5_000),
                "The surviving grandchild held the tool's stdout and was not terminated.");
    }

    private static Process? TryOpenProcess(int processId)
    {
        try
        {
            return Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
