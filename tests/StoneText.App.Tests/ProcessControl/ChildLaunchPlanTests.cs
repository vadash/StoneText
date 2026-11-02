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
    public void Automatic_synthesis_plans_every_core_but_zero_on_six_two_thread_cores()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(
            TwoThreadsPerCore(6), ChildLaunchPlan.AutomaticThreadBudget);

        Assert.Equal(ChildLaunchKind.PinnedSynthesis, plan.Kind);
        Assert.Equal(5, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L, 0xC0L, 0x300L, 0xC00L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(2, slot.ThreadCount));
        // Core zero is not in the plan: it stays free for the UI.
        Assert.DoesNotContain(0x3L, plan.Slots.Select(slot => slot.AffinityMask));
        Assert.Equal(ChildCpuPriority.BelowNormal, plan.Attributes.Cpu);
        Assert.Equal(ChildIoPriority.VeryLow, plan.Attributes.Io);
    }

    [Fact]
    public void Automatic_synthesis_plans_four_children_on_five_single_thread_cores()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(
            OneThreadPerCore(5), ChildLaunchPlan.AutomaticThreadBudget);

        Assert.Equal(4, plan.ChildCount);
        Assert.All(plan.Slots, slot => Assert.Equal(1, slot.ThreadCount));
        Assert.DoesNotContain(0x1L, plan.Slots.Select(slot => slot.AffinityMask));
    }

    [Fact]
    public void A_thread_budget_of_five_plans_two_children_on_six_two_thread_cores()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(TwoThreadsPerCore(6), cpuThreads: 5);

        // Two whole cores: the third would take the running total to six threads, over budget.
        Assert.Equal(2, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(2, slot.ThreadCount));
    }

    [Fact]
    public void A_thread_budget_above_automatic_stops_at_every_core_but_zero()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(TwoThreadsPerCore(6), cpuThreads: 99);

        Assert.Equal(5, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L, 0xC0L, 0x300L, 0xC00L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(2, slot.ThreadCount));
    }

    [Fact]
    public void A_thread_budget_of_one_still_plans_one_child()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(TwoThreadsPerCore(6), cpuThreads: 1);

        Assert.Equal(1, plan.ChildCount);
        Assert.Equal(0xCL, plan.Slots[0].AffinityMask);
        Assert.Equal(2, plan.Slots[0].ThreadCount);
    }

    [Fact]
    public void Automatic_synthesis_on_a_single_core_machine_plans_that_core()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForSynthesis(
            OneThreadPerCore(1), ChildLaunchPlan.AutomaticThreadBudget);

        Assert.Equal(1, plan.ChildCount);
        Assert.Equal(0x1L, plan.Slots[0].AffinityMask);
        Assert.Equal(1, plan.Slots[0].ThreadCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void A_thread_budget_below_automatic_is_refused(int cpuThreads)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ChildLaunchPlan.ForSynthesis(TwoThreadsPerCore(6), cpuThreads));
    }

    [Fact]
    public void Gpu_requests_plan_that_many_pinned_children()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForGpuRequests(TwoThreadsPerCore(6), gpuRequests: 2);

        Assert.Equal(ChildLaunchKind.PinnedSynthesis, plan.Kind);
        Assert.Equal(2, plan.ChildCount);
        Assert.Equal([0xCL, 0x30L], plan.Slots.Select(slot => slot.AffinityMask));
        Assert.All(plan.Slots, slot => Assert.Equal(2, slot.ThreadCount));
        Assert.Equal(ChildCpuPriority.BelowNormal, plan.Attributes.Cpu);
        Assert.Equal(ChildIoPriority.VeryLow, plan.Attributes.Io);
    }

    [Fact]
    public void Gpu_requests_never_exceed_the_cores_above_zero()
    {
        ChildLaunchPlan plan = ChildLaunchPlan.ForGpuRequests(TwoThreadsPerCore(6), gpuRequests: 99);

        Assert.Equal(5, plan.ChildCount);
        Assert.DoesNotContain(0x3L, plan.Slots.Select(slot => slot.AffinityMask));
    }

    [Fact]
    public void Zero_gpu_requests_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ChildLaunchPlan.ForGpuRequests(TwoThreadsPerCore(6), gpuRequests: 0));
    }

    /// <summary>Six cores of two threads: masks 0x3, 0xC, 0x30 and so on, as Windows enumerates SMT.</summary>
    private static ProcessorTopology TwoThreadsPerCore(int cores) => new(
        0,
        [.. Enumerable.Range(0, cores).Select(index => new ProcessorCore(index, 0b11L << (2 * index)))]);

    private static ProcessorTopology OneThreadPerCore(int cores) => new(
        0,
        [.. Enumerable.Range(0, cores).Select(index => new ProcessorCore(index, 1L << index))]);
}
