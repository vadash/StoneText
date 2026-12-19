using StoneText.App.ProcessControl;
using Xunit;

namespace StoneText.App.Tests.ProcessControl;

/// <summary>
/// The pinning half of a launch: a child that did not actually get the processors it was asked for
/// must fail the launch instead of running across every core, and a zero mask leaves the child
/// exactly as it was.
/// </summary>
[Trait("Tier", "Integration")]
public sealed class ChildAffinityTests
{
    [Fact]
    public void A_zero_mask_pins_nothing()
    {
        // A zero mask means unpinned, so the call must not need a process at all.
        ChildAffinity.Apply(IntPtr.Zero, affinityMask: 0, "ffmpeg.exe");
    }

    [Fact]
    public void Pinning_a_handle_that_is_not_a_process_fails_the_launch()
    {
        ChildLaunchException failure = Assert.Throws<ChildLaunchException>(() =>
            ChildAffinity.Apply(IntPtr.Zero, 0xC, "ffmpeg.exe"));

        Assert.Contains("0xC", failure.Message);
        Assert.Contains("ffmpeg.exe", failure.Message);
    }

    [Fact]
    public void A_read_back_that_lacks_a_requested_processor_is_a_launch_failure()
    {
        ChildLaunchException failure = Assert.Throws<ChildLaunchException>(() =>
            ChildAffinity.Verify(requested: 0xC, observed: 0x3, "ffmpeg.exe"));

        Assert.Contains("0xC", failure.Message);
        Assert.Contains("0x3", failure.Message);
        Assert.Contains("ffmpeg.exe", failure.Message);
    }

    [Fact]
    public void A_read_back_with_only_one_of_two_requested_siblings_is_a_launch_failure()
    {
        Assert.Throws<ChildLaunchException>(() => ChildAffinity.Verify(requested: 0xC, observed: 0x8, "ffmpeg.exe"));
    }

    [Fact]
    public void A_read_back_that_contains_every_requested_processor_needs_no_failure()
    {
        ChildAffinity.Verify(requested: 0xC, observed: 0xC, "ffmpeg.exe");
        // A wider read-back is not a failure: the child holds the published half, which is all
        // the plan promised it.
        ChildAffinity.Verify(requested: 0xC, observed: 0xCF, "ffmpeg.exe");
    }

    [Fact]
    public void An_over_long_command_line_names_its_length_in_the_start_failure()
    {
        string line = new('a', 30001);
        string message = WinProcess.StartFailureMessage("ffmpeg.exe", line);
        Assert.Contains("Could not start worker process 'ffmpeg.exe'.", message);
        Assert.Contains("30001 characters", message);
        Assert.Contains("32767", message);
        Assert.Equal("Could not start worker process 'ffmpeg.exe'.", WinProcess.StartFailureMessage("ffmpeg.exe", "short"));
    }

    [Fact]
    public void A_pinned_child_resumes_on_the_planned_core_and_exits()
    {
        string comspec = Environment.GetEnvironmentVariable("COMSPEC")
            ?? throw new InvalidOperationException("COMSPEC is required to start a child.");
        ChildLaunchSlot slot = ChildLaunchPlan.ForSynthesis(ProcessorTopology.Read(), cpuThreads: 1).Slots[0];
        Assert.NotEqual(0, slot.AffinityMask);

        using WinProcess.StartedChild child = WinProcess.StartSuspended(
            comspec,
            "/c exit 0",
            workingDirectory: null,
            WinProcess.MergedEnvironment(new Dictionary<string, string>()),
            ChildLaunchAttributes.Low,
            slot,
            out WinProcess.ISuspendedChildResumer resume);
        using (resume)
            resume.Resume();

        Assert.True(child.WaitForExit(30_000), "The pinned child did not exit.");
        Assert.Equal(0, child.ExitCode);
    }
}
