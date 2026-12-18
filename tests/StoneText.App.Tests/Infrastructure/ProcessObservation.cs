using System.Diagnostics;
using System.Runtime.InteropServices;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// An outside view of a running child, read through a fresh process handle instead of the
/// launcher's: the CPU priority class and IO priority level the operating system actually reports.
/// A child inherits its parent's class, so a test host that already runs at below normal would
/// hide a launch that silently set nothing; only the read-back proves the launch, and these
/// expectations are the raw operating-system values, not the app's own constants.
/// </summary>
internal static class ProcessObservation
{
    public const uint NormalPriorityClass = 0x00000020;
    public const uint BelowNormalPriorityClass = 0x00004000;
    public const int IoVeryLow = 0;
    public const int IoNormal = 2;

    private const int ProcessIoPriority = 33;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>
    /// The pid a launcher publishes once its child exists, or zero when the deadline passes
    /// first. Zero is a named failure at the call site, never a skip.
    /// </summary>
    public static int WaitForPid(Func<int> published, TimeSpan deadline)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < deadline)
        {
            int pid = published();
            if (pid != 0)
                return pid;
            Thread.Sleep(5);
        }
        return published();
    }

    /// <summary>True while the operating-system process with this pid exists and has not exited.</summary>
    public static bool ProcessAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Both levels as the operating system reports them for a live process.</summary>
    public static (uint CpuClass, int IoLevel) Read(int processId)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"Could not open process {processId} to read its scheduling class: error {Marshal.GetLastWin32Error()}.");
        }

        try
        {
            uint cpuClass = GetPriorityClass(handle);
            if (cpuClass == 0)
            {
                throw new InvalidOperationException(
                    $"Could not read the CPU priority class of process {processId}: error {Marshal.GetLastWin32Error()}.");
            }
            int status = NtQueryInformationProcess(handle, ProcessIoPriority, out int ioLevel, sizeof(int), out _);
            if (status != 0)
            {
                throw new InvalidOperationException(
                    $"Could not read the IO priority of process {processId}: the query returned 0x{status:X8}.");
            }
            return (cpuClass, ioLevel);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr process, int informationClass, out int information, int informationLength, out int returnedLength);
}
