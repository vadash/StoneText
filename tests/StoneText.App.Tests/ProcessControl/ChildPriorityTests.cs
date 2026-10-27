using StoneText.App.ProcessControl;
using Xunit;

namespace StoneText.App.Tests.ProcessControl;

/// <summary>
/// The read-back guard on a launch's scheduling class: a child that did not actually get the CPU
/// class and IO level it was asked for must fail the launch instead of running at the inherited
/// default. Both directions are refused, because a silently kept class is the whole failure mode.
/// </summary>
public sealed class ChildPriorityTests
{
    private const uint NormalPriorityClass = 0x00000020;
    private const uint BelowNormalPriorityClass = 0x00004000;
    private const int IoNormal = 2;
    private const int IoVeryLow = 0;

    [Fact]
    public void A_read_back_at_the_inherited_class_is_a_launch_failure()
    {
        ChildLaunchException failure = Assert.Throws<ChildLaunchException>(() =>
            ChildPriority.Verify(ChildLaunchAttributes.Low, NormalPriorityClass, IoVeryLow, "ffmpeg.exe"));

        Assert.Contains("below-normal CPU priority and very-low IO priority", failure.Message);
        Assert.Contains("0x00000020", failure.Message);
        Assert.Contains("ffmpeg.exe", failure.Message);
    }

    [Fact]
    public void A_read_back_at_the_wrong_io_level_alone_is_a_launch_failure()
    {
        ChildLaunchException failure = Assert.Throws<ChildLaunchException>(() =>
            ChildPriority.Verify(ChildLaunchAttributes.Low, BelowNormalPriorityClass, IoNormal, "worker.py"));

        Assert.Contains("IO level 2", failure.Message);
    }

    [Fact]
    public void A_read_back_at_a_higher_class_than_asked_is_a_launch_failure()
    {
        Assert.Throws<ChildLaunchException>(() =>
            ChildPriority.Verify(ChildLaunchAttributes.Normal, BelowNormalPriorityClass, IoNormal, "worker.py"));
    }

    [Fact]
    public void A_matching_read_back_needs_no_failure()
    {
        ChildPriority.Verify(ChildLaunchAttributes.Low, BelowNormalPriorityClass, IoVeryLow, "ffmpeg.exe");
        ChildPriority.Verify(ChildLaunchAttributes.Normal, NormalPriorityClass, IoNormal, "worker.py");
    }

    [Fact]
    public void Applying_a_class_to_a_handle_that_is_not_a_process_fails_the_launch()
    {
        ChildLaunchException failure = Assert.Throws<ChildLaunchException>(() =>
            ChildPriority.Apply(IntPtr.Zero, ChildLaunchAttributes.Low, "ffmpeg.exe"));

        Assert.Contains("setting the CPU priority class failed", failure.Message);
        Assert.Contains("below-normal CPU priority and very-low IO priority", failure.Message);
    }
}
