using System.Runtime.InteropServices;

namespace StoneText.App.Audio;

/// <summary>
/// The production <see cref="IWaveOutDevice"/>: winmm wave output of one prepared header that
/// points at the PCM buffer the app decoded. The device plays samples the app already owns
/// instead of opening the media file itself, because the application ships no media framework
/// and stages no player binary, and because one decoded buffer keeps MP3, WAV, and Ogg on a
/// single playback path.
/// </summary>
internal sealed class WinmmWaveOutDevice : IWaveOutDevice
{
    /// <summary>The system-preferred render device; winmm spells it as an id above every real id.</summary>
    private static readonly UIntPtr WaveMapper = new(0xFFFFFFFF);

    private const ushort WaveFormatPcm = 1;

    private const uint CallbackNull = 0;

    private const uint WaveHeaderDone = 0x00000001;

    /// <summary>A driver that never returns the buffer is a broken device, not a reason to hang.</summary>
    private static readonly TimeSpan BufferReturnDeadline = TimeSpan.FromSeconds(5);

    private IntPtr _handle;

    private IntPtr _header;

    private GCHandle _pcm;

    private bool _prepared;

    private bool _written;

    public void Open(int sampleRateHz, int channels, short bitsPerSample)
    {
        if (_handle != IntPtr.Zero)
            throw new WaveOutDeviceException("The audio device is already open.");
        var format = new WAVEFORMATEX
        {
            wFormatTag = WaveFormatPcm,
            nChannels = (ushort)channels,
            nSamplesPerSec = (uint)sampleRateHz,
            nAvgBytesPerSec = (uint)(sampleRateHz * channels * (bitsPerSample / 8)),
            nBlockAlign = (ushort)(channels * (bitsPerSample / 8)),
            wBitsPerSample = (ushort)bitsPerSample,
            cbSize = 0,
        };
        int result = waveOutOpen(out IntPtr handle, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, CallbackNull);
        if (result != 0)
            throw Failure("open", result);
        _handle = handle;
        _prepared = false;
        _written = false;
    }

    public void Write(byte[] pcm)
    {
        IntPtr handle = _handle;
        if (handle == IntPtr.Zero)
            throw new WaveOutDeviceException("waveOut write needs an open device.");
        if (_written)
            throw new WaveOutDeviceException("waveOut write accepts one buffer per opened device.");
        if (pcm.Length == 0)
            return;

        _pcm = GCHandle.Alloc(pcm, GCHandleType.Pinned);
        _header = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEHDR>());
        var header = new WAVEHDR
        {
            lpData = _pcm.AddrOfPinnedObject(),
            dwBufferLength = (uint)pcm.Length,
        };
        Marshal.StructureToPtr(header, _header, false);
        int result = waveOutPrepareHeader(handle, _header, (uint)Marshal.SizeOf<WAVEHDR>());
        if (result != 0)
        {
            ReleaseBuffer();
            throw Failure("prepare the buffer", result);
        }
        _prepared = true;
        result = waveOutWrite(handle, _header, (uint)Marshal.SizeOf<WAVEHDR>());
        if (result != 0)
        {
            // A header that was prepared but never queued still owns the pinned buffer, so the
            // failing call releases it here: closing afterwards would otherwise wait for a
            // "buffer returned" flag that can never arrive.
            _ = waveOutReset(handle);
            _ = waveOutUnprepareHeader(handle, _header, (uint)Marshal.SizeOf<WAVEHDR>());
            _prepared = false;
            ReleaseBuffer();
            throw Failure("start playback", result);
        }
        _written = true;
    }

    /// <summary>
    /// The device handle is cleared before any teardown call, so a second <see cref="Close"/> is a
    /// no-op even when teardown itself reported a failure.
    /// </summary>
    public void Close()
    {
        IntPtr handle = _handle;
        if (handle == IntPtr.Zero)
            return;
        _handle = IntPtr.Zero;

        int failed = 0;
        string action = "";
        if (_written)
        {
            int result = waveOutReset(handle);
            if (result != 0 && failed == 0)
            {
                failed = result;
                action = "stop";
            }
        }
        if (_prepared)
        {
            WaitForBufferReturn();
            int result = waveOutUnprepareHeader(handle, _header, (uint)Marshal.SizeOf<WAVEHDR>());
            if (result != 0 && failed == 0)
            {
                failed = result;
                action = "release the buffer";
            }
            _prepared = false;
        }
        ReleaseBuffer();

        int closing = waveOutClose(handle);
        if (closing != 0 && failed == 0)
        {
            failed = closing;
            action = "close";
        }
        if (failed != 0)
            throw Failure(action, failed);
    }

    public void Dispose() => Close();

    /// <summary>
    /// A reset marks every queued buffer done, but a driver may publish that flag shortly after
    /// the call returns, so the header is polled before it is unprepared.
    /// </summary>
    private void WaitForBufferReturn()
    {
        long deadline = Environment.TickCount64 + (long)BufferReturnDeadline.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if ((Marshal.PtrToStructure<WAVEHDR>(_header).dwFlags & WaveHeaderDone) != 0)
                return;
            Thread.Sleep(5);
        }
    }

    private void ReleaseBuffer()
    {
        if (_header != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_header);
            _header = IntPtr.Zero;
        }
        if (_pcm.IsAllocated)
            _pcm.Free();
    }

    private static WaveOutDeviceException Failure(string action, int code) =>
        new($"waveOut {action} failed with code {code}: {Describe(code)}.");

    private static string Describe(int code) => code switch
    {
        1 => "no details are available",
        2 => "the device id is out of range",
        3 => "the device is not enabled",
        4 => "the device is already allocated",
        5 => "the device handle is not valid",
        6 => "no audio driver is installed",
        7 => "the system is out of memory",
        8 => "the function is not supported",
        9 => "the error number is not valid",
        10 => "the flag is not valid",
        11 => "a parameter is not valid",
        14 => "the device is busy",
        32 => "the format is not supported",
        33 => "the buffer is still playing",
        34 => "the buffer was not prepared",
        35 => "the device is synchronous",
        _ => "the driver reported an unrecognized error",
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(
        out IntPtr waveOut, UIntPtr deviceId, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr waveOut, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr waveOut, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr waveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr waveOut, IntPtr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr waveOut);
}
