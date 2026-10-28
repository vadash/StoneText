using System.ComponentModel;
using System.Runtime.InteropServices;

namespace StoneText.App.ProcessControl;

/// <summary>
/// Pins a child to the logical processors its plan gave it while it is still suspended, and reads
/// the mask back before the child may resume. One kernel call does the pin, so a mask the OS
/// refused, or a child that kept the inherited mask, must fail the launch: a child that did not
/// actually get what it was asked for must fail the launch instead of running at the inherited
/// default and competing with the UI for every core.
/// </summary>
internal static class ChildAffinity
{
    /// <summary>
    /// Pins the suspended process to <paramref name="affinityMask"/> and verifies the read-back.
    /// A zero mask means the plan left the child unpinned, so nothing is set and nothing is read.
    /// </summary>
    public static void Apply(IntPtr processHandle, long affinityMask, string executable)
    {
        if (affinityMask == 0)
            return;

        if (!SetProcessAffinityMask(processHandle, unchecked((nuint)affinityMask)))
        {
            throw new ChildLaunchException(
                $"Could not start '{executable}' at affinity mask 0x{affinityMask:X}: setting the processor affinity failed.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }

        Verify(affinityMask, Readback(processHandle, executable), executable);
    }

    /// <summary>
    /// Refuses a read-back that does not contain every requested processor: the child may hold
    /// processors the plan did not give it, but missing one of them means the pin did not land.
    /// </summary>
    public static void Verify(long requested, long observed, string executable)
    {
        if ((observed & requested) == requested)
            return;
        throw new ChildLaunchException(
            $"Could not start '{executable}' at affinity mask 0x{requested:X}: the child read back affinity 0x{observed:X}.");
    }

    private static long Readback(IntPtr processHandle, string executable)
    {
        if (!GetProcessAffinityMask(processHandle, out nuint processMask, out _))
        {
            throw new ChildLaunchException(
                $"Could not read back the processor affinity of a launched child ('{executable}'): the query failed.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
        return unchecked((long)processMask);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessAffinityMask(IntPtr process, nuint processAffinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessAffinityMask(
        IntPtr process, out nuint processAffinityMask, out nuint systemAffinityMask);
}
