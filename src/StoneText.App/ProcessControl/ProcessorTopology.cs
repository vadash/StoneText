using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;

namespace StoneText.App.ProcessControl;

/// <summary>
/// One physical core and the logical processors (SMT siblings) it owns. <see cref="AffinityMask"/>
/// has one bit per logical processor of the reported processor group, so the mask names exactly
/// the siblings a pinned child may use.
/// </summary>
public sealed record ProcessorCore(int Index, long AffinityMask)
{
    /// <summary>How many logical processors this core owns: the threads a pinned child should use.</summary>
    public int ThreadCount => BitOperations.PopCount((ulong)AffinityMask);
}

/// <summary>
/// The machine's processor layout as Windows reports it, read once at startup and passed around
/// as an immutable record: every physical core with the bit mask of its SMT siblings. Reading it
/// per child would put a topology walk on the launch path, and the layout cannot change while the
/// app runs in any way a live re-read would honour.
/// Only the first processor group is reported: one affinity mask addresses at most 64 logical
/// processors, and the plans that consume this record stay inside that group.
/// </summary>
public sealed record ProcessorTopology(int Group, IReadOnlyList<ProcessorCore> Cores)
{
    private const int RelationProcessorCore = 0;

    // Offsets inside one SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX record, whose header is the
    // relationship (4 bytes) and the record size (4 bytes). The PROCESSOR_RELATIONSHIP body then
    // holds flags at +8, efficiency class at +9, twenty reserved bytes to +29, the group count as
    // a WORD at +30, and the first GROUP_AFFINITY at +32: a 64-bit mask at +32 and the group
    // number at +40. Masking these by hand was measured against this machine (six cores, twelve
    // logical processors, masks 0x3/0xC/0x30/0xC0/0x300/0xC00); guessing the count at +22 read
    // zero cores and a garbage mask.
    private const int GroupCountOffset = 30;
    private const int MaskOffset = 32;
    private const int GroupOffset = 40;
    private const int GroupStride = 16;

    /// <summary>Physical cores reported for the machine's first processor group.</summary>
    public int PhysicalCoreCount => Cores.Count;

    /// <summary>Logical processors reported for the machine's first processor group.</summary>
    public int LogicalProcessorCount => Cores.Sum(core => core.ThreadCount);

    /// <summary>
    /// Reads the physical-core topology once. Cores are ordered by their lowest logical processor
    /// so a plan is deterministic; a machine that reports no cores is a broken launch environment,
    /// not an empty layout.
    /// </summary>
    public static ProcessorTopology Read()
    {
        uint length = 0;
        if (!GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref length))
        {
            int error = Marshal.GetLastWin32Error();
            if (error != ErrorInsufficientBuffer)
            {
                throw new Win32Exception(
                    error, "Could not size the buffer for the processor topology.");
            }
        }
        if (length == 0)
            throw new Win32Exception("The processor topology reported no size.");

        IntPtr buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(), "Could not read the processor topology.");
            }

            var masks = new List<long>();
            int group = -1;
            int offset = 0;
            while (offset + 8 <= length)
            {
                int size = Marshal.ReadInt32(buffer, offset + 4);
                if (size <= 0 || offset + size > length)
                    break;
                if (Marshal.ReadInt32(buffer, offset) == RelationProcessorCore)
                {
                    // The SMT flag at +8 says the core has more than one logical processor; the
                    // mask itself already carries that, so it is not read.
                    int groups = Marshal.ReadInt16(buffer, offset + GroupCountOffset);
                    for (int index = 0; index < groups; index++)
                    {
                        int groupAffinity = offset + MaskOffset + (index * GroupStride);
                        if (groupAffinity + GroupStride > offset + size)
                            break;
                        int coreGroup = Marshal.ReadInt16(buffer, groupAffinity + (GroupOffset - MaskOffset));
                        long mask = Marshal.ReadInt64(buffer, groupAffinity);
                        if (mask == 0)
                            continue;
                        // Cores that live in another processor group are outside this record's
                        // single mask space; the first core seen decides which group is reported.
                        if (group >= 0 && coreGroup != group)
                            continue;
                        group = coreGroup;
                        masks.Add(mask);
                    }
                }
                offset += size;
            }

            if (masks.Count == 0)
                throw new InvalidOperationException("The processor topology reported no physical cores.");

            long[] ordered = [.. masks.OrderBy(mask => BitOperations.TrailingZeroCount((ulong)mask))];
            return new ProcessorTopology(
                group,
                [.. ordered.Select((mask, index) => new ProcessorCore(index, mask))]);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationshipType, IntPtr buffer, ref uint returnedLength);

    private const int ErrorInsufficientBuffer = 122;
}
