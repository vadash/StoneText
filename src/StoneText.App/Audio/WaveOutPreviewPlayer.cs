using System.Buffers.Binary;
using StoneText.App.ViewModels;

namespace StoneText.App.Audio;

/// <summary>
/// The production preview player: it decodes the preview through <see cref="IPreviewAudioDecoder"/>
/// and hands the PCM buffer to one <see cref="IWaveOutDevice"/>. A clip open plays only its audio
/// spans, sliced from the decoded buffer by byte offset and joined with 300 ms of silence. The
/// decode and the playback both run on a background task, so opening and starting a preview leave
/// the caller's thread at once; only <see cref="Close"/> waits, and it waits for a bounded time.
/// The player holds no file handle, because the decoder's child releases the file when it exits
/// and the buffer lives in memory; that is why the caller can delete the file after
/// <see cref="Close"/> returns.
/// </summary>
/// <remarks>
/// The two factories run on the first <see cref="Open"/> instead of in the constructor, so a
/// missing FFmpeg bundle surfaces as the preview failure event rather than as a crash while the
/// window is built.
/// </remarks>
internal sealed class WaveOutPreviewPlayer(
    Func<IPreviewAudioDecoder> decoderFactory,
    Func<IWaveOutDevice> deviceFactory) : IPreviewPlayer
{
    /// <summary>
    /// The device is held for the buffer's duration plus this margin, because the last write
    /// returns before the driver has played the final samples.
    /// </summary>
    private static readonly TimeSpan TrailingMargin = TimeSpan.FromMilliseconds(250);

    /// <summary>The silence between two assembled spans, matching the save's clip join.</summary>
    private const double JoinSeconds = 0.3;

    /// <summary>An absolute 16-bit sample at or below this value is quiet: -40 dBFS peak.</summary>
    private const int QuietSample = 327;

    /// <summary>
    /// A close waits at most this long for the background work. A cancellation kills the child and
    /// the runner waits up to five seconds for it, so the common close is far quicker than this;
    /// a decode that ignores its kill is abandoned rather than freezing the window, and the
    /// caller's delete then reports itself.
    /// </summary>
    private static readonly TimeSpan CloseDeadline = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Cancellation and playback end are polled at this interval, which keeps a close from
    /// waiting on a worker that is sleeping out a preview.
    /// </summary>
    private const int PollMilliseconds = 10;

    private readonly object _gate = new();

    private readonly ManualResetEventSlim _playRequested = new(false);

    private CancellationTokenSource? _cancellation;

    private Task _work = Task.CompletedTask;

    private IWaveOutDevice? _device;

    private int _deviceGeneration;

    private int _generation;

    /// <summary>Raised on a background thread for every failure; the message is user-visible text.</summary>
    public event Action<string>? OpenFailed;

    /// <summary>
    /// Raised on a background thread when the entry cannot be decoded; the path is the one this
    /// player was asked to open and the message is user-visible text. The caller repairs the cache
    /// by evicting that entry.
    /// </summary>
    public event Action<string, string>? DecodeFailed;

    /// <summary>Raised on a background thread when the requested playback reaches its end.</summary>
    public event Action? PlaybackFinished;

    /// <summary>
    /// Replaces the current preview. It tears the previous play down exactly like
    /// <see cref="Close"/>, then starts the decode of <paramref name="path"/> in the background.
    /// It never blocks and never throws; a decode failure arrives through
    /// <see cref="DecodeFailed"/> and every other failure through <see cref="OpenFailed"/>.
    /// </summary>
    public void Open(string path) => OpenCore(path, null);

    public void Open(string path, double startSeconds, double durationSeconds) =>
        OpenCore(path, [new PreviewSpan(startSeconds, durationSeconds)]);

    public void Open(string path, IReadOnlyList<PreviewSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(spans);
        OpenCore(path, spans.Count == 0 ? null : spans.ToArray());
    }

    private void OpenCore(string path, PreviewSpan[]? spans)
    {
        try
        {
            Close();
            CancellationTokenSource cancellation;
            int generation;
            lock (_gate)
            {
                generation = ++_generation;
                cancellation = new CancellationTokenSource();
                _cancellation = cancellation;
                _playRequested.Reset();
                _work = Task.Run(() => Run(generation, path, Normalize(spans), cancellation.Token));
            }
        }
        catch (Exception failure)
        {
            Report(failure);
        }
    }

    /// <summary>
    /// A single zero window is the whole source, the way the casting preview opens it. A list of
    /// real spans keeps its order.
    /// </summary>
    private static PreviewSpan[]? Normalize(PreviewSpan[]? spans) =>
        spans is { Length: 1 } && spans[0].Start <= 0 && spans[0].Duration <= 0 ? null : spans;

    /// <summary>
    /// Records that the decoded buffer must play. A request that arrives before the decode
    /// finishes is honoured when the buffer arrives; without a request the player holds the
    /// buffer and opens no device. It never throws.
    /// </summary>
    public void Play()
    {
        try
        {
            _playRequested.Set();
        }
        catch (Exception failure)
        {
            Report(failure);
        }
    }

    /// <summary>
    /// Stops playback and makes sure no FFmpeg child is still reading the preview file, so the
    /// caller can delete it. Safe on the UI thread, safe to call twice, and safe after a failed
    /// <see cref="Open"/>; it never throws.
    /// </summary>
    public void Close()
    {
        CancellationTokenSource? cancellation;
        Task work;
        lock (_gate)
        {
            _ = ++_generation;
            cancellation = _cancellation;
            _cancellation = null;
            work = _work;
            _work = Task.CompletedTask;
        }
        try
        {
            cancellation?.Cancel();
            work.Wait(CloseDeadline);
            CloseDevice(null);
        }
        catch (Exception failure)
        {
            Report(failure);
        }
        finally
        {
            if (cancellation is not null)
            {
                try
                {
                    cancellation.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private void Run(int generation, string path, PreviewSpan[]? spans, CancellationToken cancellation)
    {
        try
        {
            DecodedPreviewAudio decoded = decoderFactory().Decode(path, cancellation);
            var audio = new DecodedPreviewAudio(BuildBuffer(decoded.Pcm, spans));
            cancellation.ThrowIfCancellationRequested();
            if (!IsCurrent(generation))
                return;
            WaitForPlayRequest(cancellation);
            if (!IsCurrent(generation))
                return;
            PlayBuffer(generation, audio, cancellation);
            if (IsCurrent(generation))
                PlaybackFinished?.Invoke();
        }
        catch (OperationCanceledException)
        {
        }
        catch (PreviewDecodingException failure)
        {
            if (IsCurrent(generation))
                DecodeFailed?.Invoke(path, failure.Message);
        }
        catch (Exception failure)
        {
            if (IsCurrent(generation))
                Report(failure);
        }
        finally
        {
            CloseDevice(generation);
        }
    }

    /// <summary>
    /// The span list becomes one buffer in timeline order. Joins are exactly 300 ms of zero
    /// samples, and each span loses its quiet edges at the -40 dBFS peak threshold, so the
    /// audition carries the same 300 ms gap the save writes instead of stacking on top of the
    /// span's own near-silence. An all-quiet span stays as cut, which matches the save's edge
    /// step skipping an unprocessable clip.
    /// </summary>
    private static byte[] BuildBuffer(byte[] pcm, PreviewSpan[]? spans)
    {
        if (spans is null)
            return pcm;
        const int frameBytes = DecodedPreviewAudio.Channels * (DecodedPreviewAudio.BitsPerSample / 8);
        int joinBytes = (int)Math.Round(DecodedPreviewAudio.SampleRateHz * JoinSeconds) * frameBytes;
        using var joined = new MemoryStream();
        for (int index = 0; index < spans.Length; index++)
        {
            if (index > 0)
                joined.Write(new byte[joinBytes]);
            joined.Write(SpanBuffer(pcm, spans[index]));
        }
        return joined.ToArray();
    }

    private static byte[] SpanBuffer(byte[] pcm, PreviewSpan span)
    {
        const int frameBytes = DecodedPreviewAudio.Channels * (DecodedPreviewAudio.BitsPerSample / 8);
        long offset = (long)(Math.Max(0, span.Start) * DecodedPreviewAudio.BytesPerSecond);
        offset -= offset % frameBytes;
        if (offset >= pcm.Length)
            return [];
        long length = span.Duration <= 0
            ? pcm.Length - offset
            : (long)(span.Duration * DecodedPreviewAudio.BytesPerSecond);
        length -= length % frameBytes;
        length = Math.Min(Math.Max(length, 0), pcm.Length - offset);
        int start = (int)offset;
        int count = (int)length;
        int lead = 0;
        while (lead < count && Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(start + lead, 2))) <= QuietSample)
            lead += frameBytes;
        if (lead >= count)
            return pcm.AsSpan(start, count).ToArray();
        int trail = 0;
        while (trail < count - lead
            && Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(start + count - frameBytes - trail, 2))) <= QuietSample)
            trail += frameBytes;
        return pcm.AsSpan(start + lead, count - lead - trail).ToArray();
    }

    private void WaitForPlayRequest(CancellationToken cancellation)
    {
        while (!_playRequested.Wait(PollMilliseconds, cancellation))
        {
        }
    }

    /// <summary>
    /// Installing the device, opening it, and writing the buffer happen under the same gate that
    /// <see cref="Close"/> takes to detach it. That keeps one rule: whoever detaches the device
    /// from the field is its only closer, so the device is never opened after a close left it.
    /// </summary>
    private void PlayBuffer(int generation, DecodedPreviewAudio audio, CancellationToken cancellation)
    {
        lock (_gate)
        {
            if (_generation != generation)
                return;
            IWaveOutDevice device = deviceFactory();
            _device = device;
            _deviceGeneration = generation;
            device.Open(DecodedPreviewAudio.SampleRateHz, DecodedPreviewAudio.Channels, DecodedPreviewAudio.BitsPerSample);
            device.Write(audio.Pcm);
        }
        WaitOut(audio.Duration + TrailingMargin, cancellation);
    }

    private static void WaitOut(TimeSpan duration, CancellationToken cancellation)
    {
        long deadline = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
                return;
            Thread.Sleep((int)Math.Min(remaining, PollMilliseconds));
        }
    }

    private bool IsCurrent(int generation)
    {
        lock (_gate)
            return _generation == generation;
    }

    /// <summary>
    /// Closes and drops the open device. A generation, when given, must match: it stops a worker
    /// that outlived its deadline from closing the device a newer preview installed. The device
    /// is detached under the gate, so the second closer sees nothing and the call is a no-op.
    /// </summary>
    private void CloseDevice(int? generation)
    {
        IWaveOutDevice? device;
        lock (_gate)
        {
            if (generation is int owner && _deviceGeneration != owner)
                return;
            device = _device;
            _device = null;
            _deviceGeneration = 0;
        }
        if (device is null)
            return;
        try
        {
            device.Close();
        }
        catch (Exception failure)
        {
            Report(failure);
        }
    }

    private void Report(Exception failure)
    {
        string message = failure is WaveOutDeviceException
            ? $"The audio device could not play the preview: {failure.Message}"
            : failure.Message;
        OpenFailed?.Invoke(message);
    }
}
