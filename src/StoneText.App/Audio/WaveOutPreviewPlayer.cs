using StoneText.App.ViewModels;

namespace StoneText.App.Audio;

/// <summary>
/// The production preview player: it decodes the preview through <see cref="IPreviewAudioDecoder"/>
/// and hands the whole PCM buffer to one <see cref="IWaveOutDevice"/>. The decode and the playback
/// both run off the caller's thread, so the UI thread never waits for FFmpeg or for the device.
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

    /// <summary>
    /// A close waits at most this long for the background work. The tool runner already waits up
    /// to five seconds for a killed child, so the deadline above that keeps the guarantee that no
    /// FFmpeg child is alive when the close returns, in the worst case and not only the common one.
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

    private int _runningThreadId;

    /// <summary>Raised on a background thread for every failure; the message is user-visible text.</summary>
    public event Action<string>? OpenFailed;

    /// <summary>
    /// Replaces the current preview. It tears the previous play down exactly like
    /// <see cref="Close"/>, then starts the decode of <paramref name="path"/> in the background.
    /// It never blocks and never throws; a failure arrives through <see cref="OpenFailed"/>.
    /// </summary>
    public void Open(string path)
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
                _work = Task.Run(() => Run(generation, path, cancellation.Token));
            }
        }
        catch (Exception failure)
        {
            Report(failure);
        }
    }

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
            if (!IsRunningHere(work))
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

    /// <summary>
    /// A close issued from the worker thread itself must not wait for that worker, so the wait is
    /// skipped when the current thread is the one running the work.
    /// </summary>
    private bool IsRunningHere(Task work) =>
        !work.IsCompleted && Volatile.Read(ref _runningThreadId) == Environment.CurrentManagedThreadId;

    private void Run(int generation, string path, CancellationToken cancellation)
    {
        Volatile.Write(ref _runningThreadId, Environment.CurrentManagedThreadId);
        try
        {
            DecodedPreviewAudio audio = decoderFactory().Decode(path, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!IsCurrent(generation))
                return;
            WaitForPlayRequest(cancellation);
            if (!IsCurrent(generation))
                return;
            PlayBuffer(generation, audio, cancellation);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception failure)
        {
            if (IsCurrent(generation))
                Report(failure);
        }
        finally
        {
            CloseDevice(generation);
            Volatile.Write(ref _runningThreadId, 0);
        }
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
