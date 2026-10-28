namespace StoneText.App.ProcessControl;

/// <summary>Which shape of child a plan describes.</summary>
public enum ChildLaunchKind
{
    /// <summary>Local synthesis: one child per physical core, pinned to that core's siblings.</summary>
    PinnedSynthesis,

    /// <summary>A child that schedules its own threads: no affinity, only the low class.</summary>
    Unpinned,
}

/// <summary>
/// One planned child: the logical processors it may run on and the threads it may use.
/// <see cref="AffinityMask"/> zero means the child is not pinned, and <see cref="ThreadCount"/>
/// zero means the child chooses its own thread count.
/// </summary>
public sealed record ChildLaunchSlot(long AffinityMask, int ThreadCount);

/// <summary>
/// What the launcher should give every child of one batch, derived from the machine's topology
/// and the batch's width alone. Pure: nothing is started, read, or measured here.
/// A pinned child gets one physical core's whole sibling mask and one thread per sibling, because
/// a single thread pinned to both siblings uses half of each core and was measured 60% slower
/// than two threads on that affinity.
/// </summary>
public sealed record ChildLaunchPlan(
    ChildLaunchKind Kind, ChildLaunchAttributes Attributes, IReadOnlyList<ChildLaunchSlot> Slots)
{
    /// <summary>How many children the batch launches.</summary>
    public int ChildCount => Slots.Count;

    /// <summary>
    /// Plans one batch. <paramref name="width"/> is the batch's configured concurrency: it caps
    /// the child count and never creates more children than the topology can host.
    /// </summary>
    public static ChildLaunchPlan For(ProcessorTopology topology, int width, ChildLaunchKind kind)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);

        if (kind == ChildLaunchKind.Unpinned)
        {
            int children = Math.Min(width, topology.LogicalProcessorCount);
            return new ChildLaunchPlan(
                kind,
                ChildLaunchAttributes.Low,
                [.. Enumerable.Range(0, children).Select(_ => new ChildLaunchSlot(0, 0))]);
        }

        // Core zero stays free for the UI, one child per remaining core; a machine with a single
        // core has nothing to give up and pins that core. A topology with one logical processor
        // per core falls out of the same rule as one thread per child.
        IReadOnlyList<ProcessorCore> hosts = topology.Cores.Count > 1
            ? [.. topology.Cores.Skip(1)]
            : topology.Cores;
        return new ChildLaunchPlan(
            kind,
            ChildLaunchAttributes.Low,
            [.. hosts.Take(Math.Min(width, hosts.Count)).Select(core => new ChildLaunchSlot(core.AffinityMask, core.ThreadCount))]);
    }

    /// <summary>
    /// Plans a pinned synthesis batch from the machine's topology and the configured concurrency.
    /// The configured concurrency caps the width, and core zero stays free for the UI, so a value
    /// above the machine's capacity gives one child per remaining physical core and no more.
    /// A topology with one logical processor per core therefore falls back to one thread per
    /// child, which is all such a machine has to give each one.
    /// </summary>
    public static ChildLaunchPlan ForSynthesis(ProcessorTopology topology, int configuredConcurrency)
    {
        ArgumentNullException.ThrowIfNull(topology);

        // A machine that reports a single core has nothing to give up for the UI, so the width
        // floor keeps that one core in the plan instead of launching nothing.
        int width = Math.Max(
            1, Math.Min(configuredConcurrency, Math.Max(1, topology.PhysicalCoreCount - 1)));
        return For(topology, width, ChildLaunchKind.PinnedSynthesis);
    }
}
