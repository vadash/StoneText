<#
.SYNOPSIS
    The worker-mode C# interop types: Win32 window/dialog probing for the app's native
    dialogs, and the WASAPI render-device probe. Add-Type compiles each once per session.
#>

if (-not ('StoneTextSmoke.DialogNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace StoneTextSmoke
{
    public static class DialogNative
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string windowName);

        [DllImport("user32.dll")]
        public static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        private delegate bool EnumProc(IntPtr hwnd, IntPtr lparam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc proc, IntPtr lparam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        // UIA root-children enumeration does not surface the OS file dialog, so discovery
        // goes through Win32: top-level window of the pid, class #32770, title 'Import EPUB'.
        public static IntPtr FileDialogOfPid(uint target)
        {
            IntPtr hit = IntPtr.Zero;
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    var cls = new System.Text.StringBuilder(256); GetClassNameW(h, cls, 256);
                    if (cls.ToString() == "#32770")
                    {
                        var txt = new System.Text.StringBuilder(256); GetWindowTextW(h, txt, 256);
                        if (txt.ToString() == "Import EPUB") hit = h;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return hit;
        }

        // MessageBox dialogs share the app title AND class with the main window itself
        // (this app's WPF main window reports class #32770 with no native children), so
        // require the native Button/OK child only a MessageBox owns.
        public static IntPtr MessageBoxOfPid(uint target, string title)
        {
            IntPtr hit = IntPtr.Zero;
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    var cls = new System.Text.StringBuilder(256); GetClassNameW(h, cls, 256);
                    if (cls.ToString() == "#32770")
                    {
                        var txt = new System.Text.StringBuilder(256); GetWindowTextW(h, txt, 256);
                        if (txt.ToString() == title && FindWindowExW(h, IntPtr.Zero, "Button", "OK") != IntPtr.Zero) hit = h;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return hit;
        }

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hwnd);

        // Cross-process child text: GetWindowTextW refuses to send WM_GETTEXT to another
        // process's controls and returns empty, so send it explicitly.
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        public static extern IntPtr SendMessageGetTextW(IntPtr hwnd, uint message, IntPtr wParam, System.Text.StringBuilder lParam);

        private static string ClsOf(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetClassNameW(h, sb, 256); return sb.ToString(); }
        private static string TtlOf(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetWindowTextW(h, sb, 256); return sb.ToString(); }

        // Full ground truth: every visible top-level window of the pid with all children
        // (class, caption, WM_GETTEXT text). Used in failure diagnostics so a mismatch between
        // "what the finder matched" and "what is actually on screen" is visible in the report.
        public static string DumpProcessWindows(uint target)
        {
            var report = new System.Collections.Generic.List<string>();
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    report.Add(string.Format("TOP hwnd=0x{0:X} class='{1}' title='{2}'", h.ToInt64(), ClsOf(h), TtlOf(h)));
                    IntPtr prev = IntPtr.Zero;
                    while (true)
                    {
                        IntPtr c = FindWindowExW(h, prev, null, null);
                        if (c == IntPtr.Zero) break;
                        prev = c;
                        int len = (int)SendMessageW(c, 0x000E, IntPtr.Zero, IntPtr.Zero);
                        string t = "";
                        if (len > 0)
                        {
                            var sb = new System.Text.StringBuilder(len + 1);
                            SendMessageGetTextW(c, 0x000D, (IntPtr)(len + 1), sb);
                            t = sb.ToString();
                        }
                        report.Add(string.Format("  CHILD class='{0}' title='{1}' len={2} text='{3}'", ClsOf(c), TtlOf(c), len, t.Length > 120 ? t.Substring(0, 120) : t));
                    }
                }
                return true;
            }, IntPtr.Zero);
            return string.Join("\n", report);
        }
    }
}
'@
}

# Audibility proof for the preview scenarios: the peak meter of one process's audio session on
# the default render device, read through WASAPI. A nonzero session peak is the only honest
# cross-process "playback started" signal this app exposes; its UI shows no playback state.
if (-not ('StoneTextSmoke.AudioMeter' -as [type])) {
    Add-Type -TypeDefinition @'
    using System;
    using System.Runtime.InteropServices;

    namespace StoneTextSmoke
    {
        public static class AudioMeter
        {
            [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
            private sealed class MMDeviceEnumeratorCom { }

            [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceEnumerator
            {
                [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
                [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
                [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
                [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr callback);
                [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr callback);
            }

            [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceCollection
            {
                [PreserveSig] int GetCount(out int count);
                [PreserveSig] int Item(int index, out IMMDevice device);
            }

            [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDevice
            {
                [PreserveSig] int Activate(ref Guid iid, int classContext, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
                [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
                [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
                [PreserveSig] int GetState(out int state);
            }

            public static bool HasRenderDevice()
            {
                try
                {
                    var enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorCom();
                    IMMDevice device;
                    if (enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out device) != 0) return false;
                    return device != null;
                }
                catch (COMException) { return false; }
            }
        }
    }
'@
}
