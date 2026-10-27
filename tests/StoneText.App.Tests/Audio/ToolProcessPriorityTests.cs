using StoneText.App.Audio;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// A child launched through the tool runner, observed from outside while it runs: the pinned
/// FFmpeg at the below-normal CPU class and the very-low IO level. The encode is throttled to real
/// time so the child stays alive to be read, and the levels come from a fresh process handle:
/// inherited values would make an unapplied launch look correct.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class ToolProcessPriorityTests
{
    [Fact]
    public void A_tool_child_runs_below_normal_with_very_low_io()
    {
        FfmpegTools tools = FfmpegFixture.Tools;
        string caseDirectory = WorkPaths.NewCaseDirectory("tool-priority");
        using var process = new ToolProcess();
        ToolRunResult? result = null;
        Exception? failure = null;

        var run = new Thread(() =>
        {
            try
            {
                result = process.Run(
                    tools.FfmpegPath,
                    [
                        "-v", "error",
                        "-re",
                        "-f", "lavfi",
                        "-i", "anullsrc=r=24000:cl=mono",
                        "-t", "4",
                        "-y", Path.Combine(caseDirectory, "throttled.wav"),
                    ],
                    caseDirectory,
                    TimeSpan.FromMinutes(1),
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        run.Start();

        // The launcher publishes the pid only after the scheduling class is applied and read
        // back, so the observation cannot race the launch itself.
        int pid = ProcessObservation.WaitForPid(() => process.CurrentChildProcessId, TimeSpan.FromSeconds(30));
        Assert.NotEqual(0, pid);
        (uint cpuClass, int ioLevel) = ProcessObservation.Read(pid);
        Assert.Equal(ProcessObservation.BelowNormalPriorityClass, cpuClass);
        Assert.Equal(ProcessObservation.IoVeryLow, ioLevel);

        Assert.True(run.Join(TimeSpan.FromMinutes(2)), "the throttled encode must finish inside its deadline");
        Assert.Null(failure);
        Assert.Equal(0, result!.ExitCode);
    }
}
