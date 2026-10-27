using System.Numerics;
using StoneText.App.ProcessControl;
using Xunit;

namespace StoneText.App.Tests.ProcessControl;

/// <summary>
/// The startup topology read: every physical core with the mask of its SMT siblings, every
/// logical processor owned exactly once. A plan over this record pins one thread per sibling; the
/// record must therefore be right about the machine, not just plausible.
/// </summary>
public sealed class ProcessorTopologyTests
{
    [Fact]
    public void Read_reports_every_core_and_every_logical_processor_once()
    {
        ProcessorTopology topology = ProcessorTopology.Read();

        Assert.NotEmpty(topology.Cores);
        Assert.Equal(
            Enumerable.Range(0, topology.Cores.Count),
            topology.Cores.Select(core => core.Index));

        long claimed = 0;
        foreach (ProcessorCore core in topology.Cores)
        {
            Assert.True(core.AffinityMask > 0, $"core {core.Index} owns no logical processor");
            Assert.True(IsContiguous(core.AffinityMask), $"core {core.Index} mask 0x{core.AffinityMask:X} is not one run of siblings");
            Assert.Equal(0, claimed & core.AffinityMask);
            claimed |= core.AffinityMask;
        }

        Assert.Equal(BitOperations.PopCount((ulong)claimed), topology.LogicalProcessorCount);
        Assert.Equal(topology.Cores.Count, topology.PhysicalCoreCount);
        Assert.True(topology.Group >= 0, "the record must name the processor group its masks address");
        // The record covers one processor group, which a single affinity mask can address; on a
        // machine inside that limit it must agree with the count the runtime reports.
        if (Environment.ProcessorCount <= 64)
            Assert.Equal(Environment.ProcessorCount, topology.LogicalProcessorCount);
    }

    [Fact]
    public void On_this_machines_recorded_shape_every_core_still_reports_two_siblings()
    {
        ProcessorTopology topology = ProcessorTopology.Read();

        // The shape this was built against: six cores, twelve logical processors, sibling masks
        // 0x3, 0xC, 0x30, 0xC0, 0x300, 0xC00. A parsing regression that reported twelve
        // single-thread cores would keep every invariant above green, and the first consumer of
        // the plan would then pin one thread per core — the shape measured 60% slower than two.
        if (Environment.ProcessorCount != 12)
            return;
        Assert.Equal(0, topology.Group);
        Assert.Equal(6, topology.PhysicalCoreCount);
        Assert.All(topology.Cores, core => Assert.Equal(2, core.ThreadCount));
        Assert.Equal(
            [0x3L, 0xCL, 0x30L, 0xC0L, 0x300L, 0xC00L],
            topology.Cores.Select(core => core.AffinityMask));
    }

    [Fact]
    public void Read_orders_cores_by_their_lowest_logical_processor()
    {
        ProcessorTopology topology = ProcessorTopology.Read();

        int[] lowest = [.. topology.Cores.Select(core => BitOperations.TrailingZeroCount((ulong)core.AffinityMask))];
        Assert.Equal(lowest.Order(), lowest);
    }

    [Fact]
    public void Sibling_masks_of_a_two_thread_core_are_adjacent_bits()
    {
        ProcessorTopology topology = ProcessorTopology.Read();

        foreach (ProcessorCore core in topology.Cores.Where(core => core.ThreadCount > 1))
        {
            int first = BitOperations.TrailingZeroCount((ulong)core.AffinityMask);
            // Windows enumerates a core's siblings as adjacent logical processors.
            Assert.Equal((1L << core.ThreadCount) - 1, core.AffinityMask >> first);
        }
    }

    /// <summary>A run of adjacent bits: right-shifted past its trailing zeros it is 2^n - 1.</summary>
    private static bool IsContiguous(long mask)
    {
        long bits = mask >> BitOperations.TrailingZeroCount((ulong)mask);
        return (bits & (bits + 1)) == 0;
    }
}
