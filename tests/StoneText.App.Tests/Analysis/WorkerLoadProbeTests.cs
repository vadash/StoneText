using StoneText.App.Analysis;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The worker-load probe at its seam: a missing or exited process reads as no sample, and the
/// live process reports private memory and a non-negative CPU percent.
/// </summary>
public sealed class WorkerLoadProbeTests
{
    [Fact]
    public void A_missing_process_reads_as_no_sample_without_throwing()
    {
        var probe = new WorkerLoadProbe();

        Assert.Null(probe.Sample(int.MaxValue));
    }

    [Fact]
    public void The_live_process_reports_private_memory_and_cpu()
    {
        var probe = new WorkerLoadProbe();

        WorkerLoadSample? sample = probe.Sample(Environment.ProcessId);

        Assert.NotNull(sample);
        Assert.True(sample.Value.PrivateBytes > 0);
        Assert.True(sample.Value.CpuPercent >= 0);
    }
}
