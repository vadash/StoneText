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

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        // The window a scenario drives must show the screen's whole content: a row below the
        // viewport has no automation peer to read. SW_MAXIMIZE keeps the ghost desktop's own
        // resolution, so the layout the run observes is the one a maximized window really has.
        public static bool MaximizeWindow(IntPtr hwnd) => ShowWindow(hwnd, 3);

        // UIA root-children enumeration does not surface the OS file dialog, so discovery
        // goes through Win32: top-level window of the pid, class #32770, and the title the app
        // gave that picker. The title is the discriminator because the WPF main window reports
        // class #32770 too.
        public static IntPtr FileDialogTitledOfPid(uint target, string title)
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
                        if (txt.ToString() == title) hit = h;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return hit;
        }

        // The EPUB picker's own entry, kept for the flows that only ever open that one.
        public static IntPtr FileDialogOfPid(uint target) => FileDialogTitledOfPid(target, "Import EPUB");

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

# The production preview path, hosted headlessly for the EdgePreview scenario: the published
# StoneText.dll is loaded by reflection, so the smoke drives the same WaveOutPreviewPlayer,
# bundled-FFmpeg decoder, and winmm wave-output device the app runs. The player moves its own
# work onto a background thread, so every delegate handed to it is compiled C# rather than a
# PowerShell script block, which has no runspace on that thread.
if (-not ('StoneTextSmoke.PreviewProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;

namespace StoneTextSmoke
{
    public sealed class PreviewProbeResult
    {
        public int DeviceCount { get; set; }
        public bool BufferAccepted { get; set; }
        public string DeviceFailure { get; set; } = "";
        public bool OpenedWithoutFailure { get; set; }
        public string FailureMessage { get; set; } = "";
    }

    public static class PreviewProbe
    {
        private const string AudioNamespace = "StoneText.App.Audio.";
        private const int SampleRateHz = 24000;
        private const short BitsPerSample = 16;
        private const int ChannelCount = 1;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly List<string> Failures = new List<string>();

        [DllImport("winmm.dll")]
        private static extern uint waveOutGetNumDevs();

        public static PreviewProbeResult Play(string appDirectory, string audioPath, int waitMilliseconds)
        {
            var result = new PreviewProbeResult { DeviceCount = (int)waveOutGetNumDevs() };
            result.BufferAccepted = ExerciseDevice(appDirectory, out string deviceFailure);
            result.DeviceFailure = deviceFailure;
            lock (Failures) Failures.Clear();

            Assembly assembly = Assembly.LoadFrom(System.IO.Path.Combine(appDirectory, "StoneText.dll"));
            Type decoderType = Resolve(assembly, "BundledPreviewAudioDecoder");
            Type deviceType = Resolve(assembly, "WinmmWaveOutDevice");
            Type playerType = Resolve(assembly, "WaveOutPreviewPlayer");
            Type toolsType = Resolve(assembly, "FfmpegTools");
            Type decoderSeam = Resolve(assembly, "IPreviewAudioDecoder");
            Type deviceSeam = Resolve(assembly, "IWaveOutDevice");

            object tools = toolsType.GetMethod("Resolve", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { appDirectory });
            object player;
            try
            {
                object decoder = Construct(decoderType, tools);
                object device = Construct(deviceType);
                player = Construct(playerType, Constant(decoderSeam, decoder), Constant(deviceSeam, device));
            }
            catch (TargetInvocationException failure)
            {
                result.FailureMessage = Describe(failure);
                return result;
            }

            EventInfo opened = playerType.GetEvent("OpenFailed", AnyInstance);
            opened.AddEventHandler(player, Delegate.CreateDelegate(
                opened.EventHandlerType, typeof(PreviewProbe).GetMethod(nameof(Record), BindingFlags.NonPublic | BindingFlags.Static)));

            try
            {
                playerType.GetMethod("Open", AnyInstance, null, new Type[] { typeof(string) }, null).Invoke(player, new object[] { audioPath });
                playerType.GetMethod("Play", AnyInstance).Invoke(player, new object[0]);
                Wait(waitMilliseconds);
                playerType.GetMethod("Close", AnyInstance).Invoke(player, new object[0]);
            }
            catch (TargetInvocationException failure)
            {
                result.FailureMessage = Describe(failure);
                return result;
            }

            result.FailureMessage = string.Join(" | ", Messages());
            result.OpenedWithoutFailure = result.FailureMessage.Length == 0;
            return result;
        }

        private static bool ExerciseDevice(string appDirectory, out string failure)
        {
            failure = "";
            try
            {
                Assembly assembly = Assembly.LoadFrom(System.IO.Path.Combine(appDirectory, "StoneText.dll"));
                Type deviceType = Resolve(assembly, "WinmmWaveOutDevice");
                object device = Construct(deviceType);
                try
                {
                    deviceType.GetMethod("Open", AnyInstance).Invoke(device, new object[] { SampleRateHz, ChannelCount, BitsPerSample });
                    deviceType.GetMethod("Write", AnyInstance).Invoke(device, new object[] { Tone(200) });
                }
                finally
                {
                    deviceType.GetMethod("Close", AnyInstance).Invoke(device, new object[0]);
                }
                return true;
            }
            catch (TargetInvocationException thrown)
            {
                failure = Describe(thrown);
                return false;
            }
        }

        private static byte[] Tone(int milliseconds)
        {
            int frames = SampleRateHz * milliseconds / 1000;
            var samples = new byte[frames * ChannelCount * (BitsPerSample / 8)];
            for (int frame = 0; frame < frames; frame++)
            {
                short value = (short)(8000 * Math.Sin(2 * Math.PI * 440 * frame / SampleRateHz));
                byte[] bytes = BitConverter.GetBytes(value);
                for (int channel = 0; channel < ChannelCount; channel++)
                {
                    int offset = (frame * ChannelCount + channel) * 2;
                    samples[offset] = bytes[0];
                    samples[offset + 1] = bytes[1];
                }
            }
            return samples;
        }

        private static object Constant(Type seam, object instance) =>
            Expression.Lambda(typeof(Func<>).MakeGenericType(seam), Expression.Convert(Expression.Constant(instance), seam)).Compile();

        private static object Construct(Type type, params object[] arguments) =>
            type.GetConstructors(AnyInstance)[0].Invoke(arguments);

        private static Type Resolve(Assembly assembly, string name) =>
            assembly.GetType(AudioNamespace + name, true);

        private static void Wait(int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                lock (Failures)
                {
                    if (Failures.Count > 0) return;
                }
                System.Threading.Thread.Sleep(25);
            }
        }

        private static string[] Messages()
        {
            lock (Failures) return Failures.ToArray();
        }

        private static string Describe(TargetInvocationException thrown)
        {
            Exception inner = thrown.InnerException ?? thrown;
            return inner.Message;
        }

        private static void Record(string message)
        {
            lock (Failures) Failures.Add(message);
        }
    }
}
'@
}
