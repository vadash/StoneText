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
    virtual key and its scan code, which is what the app's WPF input sees from a real keyboard. A
    chord also needs its modifiers: WPF reads those from the window thread's keyboard state, which
    no message carries, so the helper holds that state for the duration of the chord's messages.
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
        private const int ErrorTimeout = 1460;

        [StructLayout(LayoutKind.Sequential)]
        private struct DROPFILES
        {
            public uint pFiles;
            public int x;
            public int y;
            public int fNC;
            public int fWide;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyW(uint code, uint mapType);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AttachThreadInput(uint attach, uint attachTo, bool attachFlag);

        [DllImport("user32.dll")]
        private static extern bool GetKeyboardState(byte[] state);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetKeyboardState(byte[] state);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int x;
            public int y;
            public uint lPrivate;
        }

        [DllImport("user32.dll")]
        private static extern bool PeekMessageW(out MSG message, IntPtr hwnd, uint min, uint max, uint remove);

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

        // The message's key payload: repeat count, the virtual key's scan code, and for a release
        // the previous-state and transition bits.
        private static IntPtr KeyDownPayload(int virtualKey)
        {
            uint scan = MapVirtualKeyW((uint)virtualKey, 0u);
            return (IntPtr)(1 | ((int)scan << 16));
        }

        private static IntPtr KeyUpPayload(int virtualKey)
        {
            uint scan = MapVirtualKeyW((uint)virtualKey, 0u);
            return (IntPtr)(1 | ((int)scan << 16) | (1 << 30) | (1 << 31));
        }

        // One key press as WPF's input sees a real one: a down and an up message, both carrying
        // the virtual key, its scan code, and the up message's previous-state and transition
        // bits. Returns whether both messages were queued.
        public static bool Key(IntPtr hwnd, int virtualKey)
        {
            bool queuedDown = PostMessageW(hwnd, WmKeyDown, (IntPtr)virtualKey, KeyDownPayload(virtualKey));
            bool queuedUp = PostMessageW(hwnd, WmKeyUp, (IntPtr)virtualKey, KeyUpPayload(virtualKey));
            return queuedDown && queuedUp;
        }

        // One chord: each modifier's own down message, the key's press, its release, and the
        // modifier releases in reverse order. A key message does not carry its modifiers: WPF
        // reads them from the window thread's keyboard state, which no message changes, so the
        // helper attaches the harness thread to that thread, holds the modifiers down while the
        // window handles the messages, and restores the state afterwards. The messages are sent
        // synchronously, so the window reads the held state before it is restored.
        public static bool Chord(IntPtr hwnd, int virtualKey, int[] modifierKeys)
        {
            uint processId;
            uint ownerThread = GetWindowThreadProcessId(hwnd, out processId);
            uint currentThread = GetCurrentThreadId();
            bool attached = false;
            bool stateSaved = false;
            var original = new byte[256];
            try
            {
                // A thread with no message queue cannot attach, and this harness thread is a worker.
                MSG queued;
                PeekMessageW(out queued, IntPtr.Zero, 0u, 0u, 0u);
                if (ownerThread != 0 && ownerThread != currentThread)
                {
                    attached = AttachThreadInput(currentThread, ownerThread, true);
                    if (!attached)
                        throw new InvalidOperationException(
                            "the harness thread did not attach to the window's input thread: " + Marshal.GetLastWin32Error());
                }

                stateSaved = GetKeyboardState(original);
                var held = new byte[256];
                Array.Copy(original, held, original.Length);
                foreach (int modifierKey in modifierKeys)
                {
                    held[modifierKey] = 0x80;
                    held[LeftModifierIndex(modifierKey)] = 0x80;
                }
                if (!SetKeyboardState(held))
                    throw new InvalidOperationException(
                        "the harness thread did not set the modifier state: " + Marshal.GetLastWin32Error());

                bool delivered = true;
                foreach (int modifierKey in modifierKeys)
                    delivered = SendKey(hwnd, WmKeyDown, modifierKey, KeyDownPayload(modifierKey)) && delivered;
                delivered = SendKey(hwnd, WmKeyDown, virtualKey, KeyDownPayload(virtualKey)) && delivered;
                delivered = SendKey(hwnd, WmKeyUp, virtualKey, KeyUpPayload(virtualKey)) && delivered;
                for (int index = modifierKeys.Length - 1; index >= 0; index--)
                    delivered = SendKey(hwnd, WmKeyUp, modifierKeys[index], KeyUpPayload(modifierKeys[index])) && delivered;
                return delivered;
            }
            finally
            {
                if (stateSaved)
                    SetKeyboardState(original);
                if (attached)
                    AttachThreadInput(currentThread, ownerThread, false);
            }
        }

        // The generic modifier's left-hand key is the one WPF's gesture matching reads.
        private static int LeftModifierIndex(int virtualKey)
        {
            switch (virtualKey)
            {
                case 0x11: return 0xA2; // VK_CONTROL, VK_LCONTROL
                case 0x10: return 0xA0; // VK_SHIFT, VK_LSHIFT
                case 0x12: return 0xA4; // VK_MENU, VK_LMENU
                default: return virtualKey;
            }
        }

        // A handler that opens a modal dialog stays inside the message until that dialog closes,
        // so the send reaches its timeout after the message was already delivered. ERROR_TIMEOUT
        // therefore means the window is still handling the key, which is a delivery, not a loss.
        private static bool SendKey(IntPtr hwnd, uint message, int virtualKey, IntPtr payload)
        {
            IntPtr result;
            if (SendMessageTimeoutW(hwnd, message, (IntPtr)virtualKey, payload,
                SmtoBlock | SmtoAbortIfHung, 2000u, out result) != IntPtr.Zero)
                return true;
            return Marshal.GetLastWin32Error() == ErrorTimeout;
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

# Presses one key gesture on the window; focus is the caller's, set through UIA. A gesture with
# modifiers is one chord: the modifier keys go down before the key and up after it.
function Send-WindowKey {
    param(
        [IntPtr]$MainHwnd,
        [ValidateSet('Up', 'Down', 'Enter', 'Space', 'A', 'C', 'D1', 'D2', 'D3', 'D4', 'O', 'OemComma',
            'Oem3', 'Escape', 'PageUp', 'PageDown', 'Home', 'End')] [string]$Key,
        [ValidateSet('Control', 'Shift', 'Alt')] [string[]]$Modifiers = @()
    )
    $virtualKey = switch ($Key) {
        'Up' { 0x26 }
        'Down' { 0x28 }
        'Enter' { 0x0D }
        'Space' { 0x20 }
        'A' { 0x41 }
        'C' { 0x43 }
        'D1' { 0x31 }
        'D2' { 0x32 }
        'D3' { 0x33 }
        'D4' { 0x34 }
        'O' { 0x4F }
        'OemComma' { 0xBC }
        'Oem3' { 0xC0 }
        'Escape' { 0x1B }
        'PageUp' { 0x21 }
        'PageDown' { 0x22 }
        'Home' { 0x24 }
        'End' { 0x23 }
    }
    if (@($Modifiers).Count -eq 0) {
        if (-not [StoneTextSmoke.WindowMessages]::Key($MainHwnd, $virtualKey)) {
            throw "the window did not queue the '$Key' key messages."
        }
        return
    }
    $modifierKeys = @(foreach ($modifier in $Modifiers) {
            switch ($modifier) {
                'Control' { 0x11 }
                'Shift' { 0x10 }
                'Alt' { 0x12 }
            }
        })
    if (-not [StoneTextSmoke.WindowMessages]::Chord($MainHwnd, $virtualKey, [int[]]$modifierKeys)) {
        throw "the window did not handle the '$($Modifiers -join '+')+$Key' chord."
    }
}

# One screen gesture with its proof: the chord posts, then the probe must accept within its
# wait. A chord the UI thread drops while a screen swaps or the warm-up holds it is re-sent
# until its marker shows, up to MaxAttempts. Every chord names what proves it landed, so a
# gesture that never lands fails naming its destination instead of hanging the steps after.
function Send-ChordUntil {
    param(
        [Parameter(Mandatory)] $Driver,
        [IntPtr]$MainHwnd,
        [ValidateSet('Up', 'Down', 'Enter', 'Space', 'A', 'C', 'D1', 'D2', 'D3', 'D4', 'O', 'OemComma',
            'Oem3', 'Escape', 'PageUp', 'PageDown', 'Home', 'End')] [string]$Key,
        [ValidateSet('Control', 'Shift', 'Alt')] [string[]]$Modifiers = @('Control'),
        [scriptblock]$Probe,
        [string]$Description,
        [int]$MaxAttempts = 3,
        [int]$Seconds = 8
    )
    if ($null -eq $Probe) { throw 'Send-ChordUntil needs a Probe that returns the landed marker or $null.' }
    $attempts = 0
    $found = $null
    while ($null -eq $found -and $attempts -lt $MaxAttempts) {
        $attempts++
        Send-WindowKey $MainHwnd -Key $Key -Modifiers $Modifiers
        $found = Wait-UiaCondition -Driver $Driver -PollMilliseconds 200 -TimeoutSeconds $Seconds -Optional `
            -Description $Description -Probe $Probe -StateOf { param($value) $Description }
    }
    if ($null -eq $found) { throw "$Description never landed after $MaxAttempts tries." }
    return [ordered]@{ found = $found; attempts = $attempts }
}
