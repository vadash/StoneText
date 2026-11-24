using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// A throwaway Windows desktop. App and helper processes started here can never create, focus, or
/// activate a window on the user's desktop. All windows die with their processes before the
/// desktop handle is closed.
/// </summary>
internal sealed class DesktopSession : IDisposable
{
    private IntPtr _handle;

    private DesktopSession(string name, IntPtr handle)
    {
        Name = name;
        _handle = handle;
    }

    public string Name { get; }

    public static DesktopSession Create()
    {
        string name = $"StoneTextTests_{Guid.NewGuid():N}";
        IntPtr handle = NativeMethods.CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, NativeMethods.GenericAll, IntPtr.Zero);
        if (handle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateDesktopW failed for '{name}'.");
        return new DesktopSession(name, handle);
    }

    /// <summary>Launches a process on this desktop with redirected stdout/stderr pipes.</summary>
    public AppProcess Launch(string exePath, string arguments = "", string? workingDirectory = null)
    {
        var inheritable = new NativeMethods.SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>(),
            bInheritHandle = true,
        };

        NativeMethods.CreatePipe(out IntPtr outRead, out IntPtr outWrite, ref inheritable, 0);
        NativeMethods.CreatePipe(out IntPtr errRead, out IntPtr errWrite, ref inheritable, 0);
        NativeMethods.SetHandleInformation(outRead, NativeMethods.HandleFlagInherit, 0);
        NativeMethods.SetHandleInformation(errRead, NativeMethods.HandleFlagInherit, 0);
        IntPtr stdin = NativeMethods.CreateFileW(
            "NUL", NativeMethods.GenericRead, NativeMethods.FileShareReadWrite, ref inheritable,
            NativeMethods.OpenExisting, 0, IntPtr.Zero);

        var startup = new NativeMethods.STARTUPINFOW
        {
            cb = (uint)Marshal.SizeOf<NativeMethods.STARTUPINFOW>(),
            lpDesktop = Name,
            dwFlags = NativeMethods.StartfUseStdHandles | NativeMethods.StartfUseShowWindow,
            wShowWindow = NativeMethods.SwShowMinNoActive,
            hStdInput = stdin,
            hStdOutput = outWrite,
            hStdError = errWrite,
        };

        if (!NativeMethods.CreateProcessW(
                exePath,
                $"\"{exePath}\" {arguments}".TrimEnd(),
                IntPtr.Zero,
                IntPtr.Zero,
                inheritHandles: true,
                creationFlags: 0,
                environment: IntPtr.Zero,
                currentDirectory: workingDirectory,
                ref startup,
                out NativeMethods.PROCESS_INFORMATION info))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateProcessW failed for '{exePath}'.");
        }

        NativeMethods.CloseHandle(info.hThread);
        NativeMethods.CloseHandle(outWrite);
        NativeMethods.CloseHandle(errWrite);
        if (stdin != IntPtr.Zero)
            NativeMethods.CloseHandle(stdin);

        var process = Process.GetProcessById(info.dwProcessId);
        _ = process.Handle;
        NativeMethods.CloseHandle(info.hProcess);
        return new AppProcess(process, WrapPipe(outRead), WrapPipe(errRead));
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            NativeMethods.CloseDesktop(_handle);
            _handle = IntPtr.Zero;
        }
    }

    private static StreamReader WrapPipe(IntPtr readHandle) =>
        new(new FileStream(new SafeFileHandle(readHandle, ownsHandle: true), FileAccess.Read, 4096, isAsync: false), Encoding.UTF8);
}
