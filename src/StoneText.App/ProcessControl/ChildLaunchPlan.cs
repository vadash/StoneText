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
    /// A synthesis thread budget of every SMT sibling of every physical core except core zero.
    /// </summary>
    public const int AutomaticThreadBudget = -1;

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
    /// Plans a pinned synthesis batch from the machine's topology and a total thread budget.
    /// <see cref="AutomaticThreadBudget"/> uses every sibling of every physical core except core
    /// zero. A positive budget is floored to whole cores inside that same set: the first core is
    /// always planned, then the next only while the cores' threads stay within the budget, so an
    /// override never plans more children than automatic does. Core zero stays free for the UI;
    /// a machine with a single core has nothing to give up and plans that one core.
    /// </summary>
    public static ChildLaunchPlan ForSynthesis(ProcessorTopology topology, int cpuThreads)
    {
        ArgumentNullException.ThrowIfNull(topology);
        if (cpuThreads != AutomaticThreadBudget)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(cpuThreads, 1);
        }

        // The same set of hosts For pins to: every core but zero, or the only core there is.
        IReadOnlyList<ProcessorCore> hosts = topology.Cores.Count > 1
            ? [.. topology.Cores.Skip(1)]
            : topology.Cores;

        if (cpuThreads == AutomaticThreadBudget)
        {
            return For(topology, hosts.Count, ChildLaunchKind.PinnedSynthesis);
        }

        // Whole cores only: the first core is planned whatever its thread count, because a plan
        // with no child has nothing to launch.
        int children = 0;
        int threads = 0;
        foreach (ProcessorCore core in hosts)
        {
            if (children > 0 && threads + core.ThreadCount > cpuThreads)
            {
                break;
            }

            children++;
            threads += core.ThreadCount;
        }

        return For(topology, children, ChildLaunchKind.PinnedSynthesis);
    }

    /// <summary>
    /// Plans a pinned batch of <paramref name="gpuRequests"/> children, one per physical core above
    /// core zero, each pinned to that core's whole sibling mask with one thread per sibling. Core
    /// zero stays free for the UI, so a request wider than the machine stops at its capacity.
    /// </summary>
    public static ChildLaunchPlan ForGpuRequests(ProcessorTopology topology, int gpuRequests) =>
        For(topology, gpuRequests, ChildLaunchKind.PinnedSynthesis);
}
