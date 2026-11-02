<#
.SYNOPSIS
    Delivery of a Windows file-drop message and of key messages to the scenario's window on its
    ghost desktop.

.DESCRIPTION
    The run has no cursor, no activation, and no input-desktop access: an OLE drag cannot be
    started against a window on a non-input desktop, and UIA cannot carry either a file payload
    or a keystroke. Both are therefore window messages to the same handle the user would reach.

    A file drop is the shell's classic WM_DROPFILES message carrying a DROPFILES block: the block
    is allocated inside the app's own process and the message is delivered synchronously, so the
    app reads the dropped path exactly as it reads one Explorer sends. The key messages carry the
    virtual key and its scan code, which is what the app's WPF input sees from a real keyboard.
#>

if (-not ('StoneTextSmoke.WindowMessages' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace StoneTextSmoke
{
    public static class WindowMessages
    {
        private const uint ProcessAccess = 0x0008u | 0x0010u | 0x0020u | 0x0400u; // VM_OPERATION, VM_WRITE, VM_READ, QUERY_INFORMATION
        private const uint MemCommit = 0x1000u;
        private const uint MemReserve = 0x2000u;
        private const uint MemRelease = 0x8000u;
        private const uint PageReadWrite = 0x04u;
        private const uint WmDropFiles = 0x0233u;
        // The window frees a shell-supplied block but never a block a sender allocated in its own
        // address space, so the harness marks the message's unused lParam with this word.
        private const int HarnessBlock = 0x53544F4E;
        private const uint WmKeyDown = 0x0100u;
        private const uint WmKeyUp = 0x0101u;
        private const uint SmtoBlock = 0x0001u;
        private const uint SmtoAbortIfHung = 0x0002u;

        [StructLayout(LayoutKind.Sequential)]
        private struct DROPFILES
        {
            public uint pFiles;
            public int x;
            public int y;
            public int fNC;
            public int fWide;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyW(uint code, uint mapType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint type);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, UIntPtr size, IntPtr written);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        // The payload the shell builds for WM_DROPFILES: the header, then the dropped path as a
        // double-NUL-terminated wide string. Returns the delivery outcome; a thrown message is a
        // harness fault, a returned one is the app's answer.
        public static string Drop(int processId, IntPtr hwnd, string path, int timeoutMilliseconds)
        {
            IntPtr process = IntPtr.Zero;
            IntPtr block = IntPtr.Zero;
            try
            {
                process = OpenProcess(ProcessAccess, false, processId);
                if (process == IntPtr.Zero)
                    return "OpenProcess failed: " + Marshal.GetLastWin32Error();

                byte[] name = Encoding.Unicode.GetBytes(path + "\0\0");
                int header = Marshal.SizeOf(typeof(DROPFILES));
                var payload = new byte[header + name.Length];
                // pFiles, pt, fNC, fWide in the structure's own layout; the path follows it.
                BitConverter.GetBytes((uint)header).CopyTo(payload, 0);
                BitConverter.GetBytes(1).CopyTo(payload, 16);
                name.CopyTo(payload, header);

                block = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)payload.Length, MemCommit | MemReserve, PageReadWrite);
                if (block == IntPtr.Zero)
                    return "VirtualAllocEx failed: " + Marshal.GetLastWin32Error();
                if (!WriteProcessMemory(process, block, payload, (UIntPtr)payload.Length, IntPtr.Zero))
                    return "WriteProcessMemory failed: " + Marshal.GetLastWin32Error();

                IntPtr result;
                IntPtr answered = SendMessageTimeoutW(
                    hwnd, WmDropFiles, block, (IntPtr)HarnessBlock, SmtoBlock | SmtoAbortIfHung, (uint)timeoutMilliseconds, out result);
                return answered == IntPtr.Zero
                    ? "the window did not process WM_DROPFILES: " + Marshal.GetLastWin32Error()
                    : "WM_DROPFILES";
            }
            finally
            {
                if (block != IntPtr.Zero)
                    VirtualFreeEx(process, block, UIntPtr.Zero, MemRelease);
                if (process != IntPtr.Zero)
                    CloseHandle(process);
            }
        }

        // One key press as WPF's input sees a real one: a down and an up message, both carrying
        // the virtual key, its scan code, and the up message's previous-state and transition
        // bits. Returns whether both messages were queued.
        public static bool Key(IntPtr hwnd, int virtualKey)
        {
            uint scan = MapVirtualKeyW((uint)virtualKey, 0u);
            IntPtr down = (IntPtr)(1 | ((int)scan << 16));
            IntPtr up = (IntPtr)(1 | ((int)scan << 16) | (1 << 30) | (1 << 31));
            bool queuedDown = PostMessageW(hwnd, WmKeyDown, (IntPtr)virtualKey, down);
            bool queuedUp = PostMessageW(hwnd, WmKeyUp, (IntPtr)virtualKey, up);
            return queuedDown && queuedUp;
        }
    }
}
'@
}

# Delivers one file drop to the window; a window that never answers names why.
function Send-FileDrop {
    param([IntPtr]$MainHwnd, [string]$Path, [int]$TimeoutSeconds = 30)
    if ($MainHwnd -eq [IntPtr]::Zero) { throw 'a file drop needs the window handle to deliver to.' }
    if (-not (Test-Path -LiteralPath $Path)) { throw "the file to drop does not exist: $Path" }
    $outcome = [StoneTextSmoke.WindowMessages]::Drop([int]$job.ProcessId, $MainHwnd, $Path, $TimeoutSeconds * 1000)
    if ($outcome -notlike 'WM_DROPFILES*') { throw "the window did not accept the drop: $outcome" }
    return $outcome
}

# Posts one key press to the window's message queue; focus is the caller's, set through UIA.
function Send-WindowKey {
    param([IntPtr]$MainHwnd, [ValidateSet('Up', 'Down', 'Enter', 'Space')] [string]$Key)
    $virtualKey = switch ($Key) {
        'Up' { 0x26 }
        'Down' { 0x28 }
        'Enter' { 0x0D }
        'Space' { 0x20 }
    }
    if (-not [StoneTextSmoke.WindowMessages]::Key($MainHwnd, $virtualKey)) {
        throw "the window did not queue the '$Key' key messages."
    }
}
