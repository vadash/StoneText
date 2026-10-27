using System.ComponentModel;
using System.Runtime.InteropServices;

namespace StoneText.App.ProcessControl;

/// <summary>
/// Applies a child's scheduling class while it is still suspended and reads both levels back
/// before it may resume. The CPU class and the IO priority are two separate operating-system
/// calls that each verify on its own: the combined "background" mode is refused by
/// CreateProcess-ed children (ERROR_INVALID_PARAMETER) and the memory-priority variant is not
/// available to them either, so neither can stand in for the two.
/// </summary>
internal static class ChildPriority
{
    /// <summary>NORMAL_PRIORITY_CLASS.</summary>
    public const uint NormalPriorityClass = 0x00000020;

    /// <summary>BELOW_NORMAL_PRIORITY_CLASS.</summary>
    public const uint BelowNormalPriorityClass = 0x00004000;

    /// <summary>IoPriorityHintVeryLow.</summary>
    public const int IoVeryLow = 0;

    /// <summary>IoPriorityHintNormal.</summary>
    public const int IoNormal = 2;

    // ProcessIoPriority. Set on the process, it applies to every thread the child has and every
    // thread it creates later, which is why no per-thread call follows.
    private const int ProcessIoPriority = 33;

    /// <summary>
    /// Applies both levels to the suspended process and verifies each read-back. Any failure is a
    /// <see cref="ChildLaunchException"/>: the caller terminates the child, so a wrong class can
    /// never run unnoticed.
    /// </summary>
    public static void Apply(IntPtr processHandle, ChildLaunchAttributes attributes, string executable)
    {
        if (!SetPriorityClass(processHandle, CpuClass(attributes.Cpu)))
        {
            throw new ChildLaunchException(
                $"Could not start '{executable}' at {Describe(attributes)}: setting the CPU priority class failed.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }

        int level = IoLevel(attributes.Io);
        int status = NtSetInformationProcess(processHandle, ProcessIoPriority, ref level, sizeof(int));
        if (status != 0)
        {
            throw new ChildLaunchException(
                $"Could not start '{executable}' at {Describe(attributes)}: setting the IO priority failed with 0x{status:X8}.");
        }

        Verify(attributes, GetPriorityClass(processHandle), QueryIoLevel(processHandle), executable);
    }

    /// <summary>
    /// Refuses any read-back that disagrees with the request, in either direction: a child that
    /// silently kept an inherited class is exactly the failure this guard exists for.
    /// </summary>
    public static void Verify(
        ChildLaunchAttributes requested, uint observedCpuClass, int observedIoLevel, string executable)
    {
        if (observedCpuClass == CpuClass(requested.Cpu) && observedIoLevel == IoLevel(requested.Io))
            return;
        throw new ChildLaunchException(
            $"Could not start '{executable}' at {Describe(requested)}: the child read back CPU class "
            + $"0x{observedCpuClass:X8} and IO level {observedIoLevel}.");
    }

    private static int QueryIoLevel(IntPtr processHandle)
    {
        int status = NtQueryInformationProcess(processHandle, ProcessIoPriority, out int level, sizeof(int), out _);
        if (status != 0)
        {
            throw new ChildLaunchException(
                $"Could not read back the IO priority of a launched child: the query failed with 0x{status:X8}.");
        }
        return level;
    }

    private static uint CpuClass(ChildCpuPriority priority) => priority == ChildCpuPriority.BelowNormal
        ? BelowNormalPriorityClass
        : NormalPriorityClass;

    private static int IoLevel(ChildIoPriority priority) => priority == ChildIoPriority.VeryLow
        ? IoVeryLow
        : IoNormal;

    private static string Describe(ChildLaunchAttributes attributes) => (attributes.Cpu, attributes.Io) switch
    {
        (ChildCpuPriority.BelowNormal, ChildIoPriority.VeryLow) => "below-normal CPU priority and very-low IO priority",
        (ChildCpuPriority.Normal, ChildIoPriority.Normal) => "normal CPU priority and normal IO priority",
        _ => $"{attributes.Cpu} CPU priority and {attributes.Io} IO priority",
    };

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(IntPtr process);

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationProcess(
        IntPtr process, int informationClass, ref int information, int informationLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr process, int informationClass, out int information, int informationLength, out int returnedLength);
}
