using StoneText.App.ProcessControl;
using Xunit;

namespace StoneText.App.Tests.ProcessControl;

/// <summary>
/// The launch plan is a pure function of a topology record and a width: how many children, which
/// siblings each may use, how many threads each may run, and the scheduling class they start at.
/// The two topologies here are the shapes the plan has to get right — six cores of two threads,
/// where pinning both siblings to one thread would halve each core, and four cores of one thread,
/// which falls back to one thread per child — plus the width cap the caller imposes.
/// </summary>
public sealed class ChildLaunchPlanTests
{
    [Fact]
    public void Six_cores_of_two_threads_plan_five_children_pinned_to_cores_one_to_five()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.For(TwoThreadsPerCore(6), width: 8, ChildLaunchKind.PinnedSynthesis);

        Assert.Equal(5, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L, 0xC0L, 0x300L, 0xC00L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(2, slot.ThreadCount));
        // Core zero is not in the plan: it stays free for the UI.
        Assert.DoesNotContain(0x3L, plan.Slots.Select(slot => slot.AffinityMask));
        Assert.Equal(ChildCpuPriority.BelowNormal, plan.Attributes.Cpu);
        Assert.Equal(ChildIoPriority.VeryLow, plan.Attributes.Io);
    }

    [Fact]
    public void Four_cores_of_one_thread_plan_three_children_with_one_thread_each()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.For(OneThreadPerCore(4), width: 8, ChildLaunchKind.PinnedSynthesis);

        Assert.Equal(3, plan.ChildCount);
        Assert.Equal([0x2L, 0x4L, 0x8L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(1, slot.ThreadCount));
        Assert.Equal(ChildCpuPriority.BelowNormal, plan.Attributes.Cpu);
        Assert.Equal(ChildIoPriority.VeryLow, plan.Attributes.Io);
    }

    [Fact]
    public void The_configured_width_caps_the_child_count()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.For(TwoThreadsPerCore(6), width: 2, ChildLaunchKind.PinnedSynthesis);

        Assert.Equal(2, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L], plan.Slots.Select(slot => slot.AffinityMask));
    }

    [Fact]
    public void A_width_wider_than_the_machine_never_creates_more_children_than_cores()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.For(TwoThreadsPerCore(6), width: 99, ChildLaunchKind.PinnedSynthesis);

        Assert.Equal(5, plan.ChildCount);
        Assert.Equal(5, plan.Slots.Select(slot => slot.AffinityMask).Distinct().Count());
    }

    [Fact]
    public void A_single_core_machine_still_plans_its_only_core()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.For(OneThreadPerCore(1), width: 4, ChildLaunchKind.PinnedSynthesis);

        Assert.Equal(1, plan.ChildCount);
        Assert.Equal(0x1L, plan.Slots[0].AffinityMask);
        Assert.Equal(1, plan.Slots[0].ThreadCount);
    }

    [Fact]
    public void An_unpinned_child_is_only_throttled()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.For(TwoThreadsPerCore(6), width: 3, ChildLaunchKind.Unpinned);

        Assert.Equal(3, plan.ChildCount);
        Assert.All(plan.Slots, slot =>
        {
            Assert.Equal(0, slot.AffinityMask);
            Assert.Equal(0, slot.ThreadCount);
        });
        Assert.Equal(ChildCpuPriority.BelowNormal, plan.Attributes.Cpu);
        Assert.Equal(ChildIoPriority.VeryLow, plan.Attributes.Io);
    }

    [Fact]
    public void A_width_of_zero_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ChildLaunchPlan.For(TwoThreadsPerCore(6), width: 0, ChildLaunchKind.PinnedSynthesis));
    }

    [Fact]
    public void A_synthesis_plan_caps_its_width_at_the_configured_concurrency()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(TwoThreadsPerCore(6), configuredConcurrency: 4);

        Assert.Equal(ChildLaunchKind.PinnedSynthesis, plan.Kind);
        Assert.Equal(4, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L, 0xC0L, 0x300L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(2, slot.ThreadCount));
    }

    [Fact]
    public void A_synthesis_plan_wider_than_the_machine_stops_at_physical_cores_minus_one()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(TwoThreadsPerCore(6), configuredConcurrency: 99);

        Assert.Equal(5, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L, 0xC0L, 0x300L, 0xC00L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(2, slot.ThreadCount));
    }

    [Fact]
    public void A_synthesis_plan_on_one_logical_processor_per_core_uses_one_thread_per_child()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(OneThreadPerCore(5), configuredConcurrency: 99);

        Assert.Equal(4, plan.ChildCount);
        Assert.All(plan.Slots, slot => Assert.Equal(1, slot.ThreadCount));
        Assert.DoesNotContain(0x1L, plan.Slots.Select(slot => slot.AffinityMask));
    }

    [Fact]
    public void A_synthesis_plan_on_a_single_core_machine_still_plans_one_child()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(OneThreadPerCore(1), configuredConcurrency: 3);

        Assert.Equal(1, plan.ChildCount);
        Assert.Equal(0x1L, plan.Slots[0].AffinityMask);
        Assert.Equal(1, plan.Slots[0].ThreadCount);
    }

    [Fact]
    public void A_synthesis_plan_below_one_configured_child_still_plans_one()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(TwoThreadsPerCore(6), configuredConcurrency: 0);

        Assert.Equal(1, plan.ChildCount);
        Assert.Equal(0xCL, plan.Slots[0].AffinityMask);
        Assert.Equal(2, plan.Slots[0].ThreadCount);
    }

    /// <summary>Six cores of two threads: masks 0x3, 0xC, 0x30 and so on, as Windows enumerates SMT.</summary>
    private static ProcessorTopology TwoThreadsPerCore(int cores) => new(
        0,
        [.. Enumerable.Range(0, cores).Select(index => new ProcessorCore(index, 0b11L << (2 * index)))]);

    private static ProcessorTopology OneThreadPerCore(int cores) => new(
        0,
        [.. Enumerable.Range(0, cores).Select(index => new ProcessorCore(index, 1L << index))]);
}
