using StoneText.App.Audio;
using StoneText.App.ViewModels;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The preview player over its two seams: a fake decoder supplies the PCM and a fake device
/// records how it was opened and written. The tests prove the player's contract, which is that
/// the decode runs off the caller's thread, the buffer reaches a device opened at the decoder's
/// format, a close before the decode finishes opens no device, an entry that cannot be decoded
/// arrives as one <see cref="IPreviewPlayer.DecodeFailed"/> carrying its path, and every other
/// failure arrives as one user-readable <see cref="IPreviewPlayer.OpenFailed"/>.
/// </summary>
public sealed class WaveOutPreviewPlayerTests
{
    private static readonly TimeSpan SettleDeadline = TimeSpan.FromSeconds(10);

    [Fact]
    public void An_open_and_play_writes_the_decoded_bytes_to_a_device_at_the_decoder_format()
    {
        var audio = new DecodedPreviewAudio([0x01, 0x02, 0x03, 0x04]);
        var decoder = new StubDecoder(audio);
        var device = new RecordingDevice();
        var player = Player(decoder, () => device);
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\sentence.mp3");
        player.Play();

        Assert.True(device.Written.Wait(SettleDeadline), "The decoded buffer never reached the device.");
        Assert.Equal([@"C:\previews\sentence.mp3"], decoder.Paths);
        Assert.Equal((24000, 1, (short)16), device.OpenedFormat);
        Assert.Equal(audio.Pcm, device.WrittenBytes);
        player.Close();
        Assert.Empty(opened.Messages);
    }

    [Fact]
    public void The_decode_runs_off_the_calling_thread()
    {
        int callingThread = Environment.CurrentManagedThreadId;
        var decoder = new StubDecoder(new DecodedPreviewAudio([0x01, 0x02]));
        var player = Player(decoder, () => new RecordingDevice());
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\sentence.mp3");

        Assert.True(decoder.Called.Wait(SettleDeadline), "The decoder was never called.");
        Assert.NotEqual(callingThread, decoder.ThreadId);
        player.Close();
        Assert.Empty(opened.Messages);
    }

    [Fact]
    public void A_close_before_the_decode_finishes_opens_no_device_and_releases_the_file()
    {
        string directory = Path.Combine(Path.GetTempPath(), "stonetext-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "sentence.mp3");
        File.WriteAllBytes(path, [0x49, 0x44, 0x33]);
        var decoder = new StubDecoder(new DecodedPreviewAudio([0x01, 0x02])) { Gate = new ManualResetEventSlim(false) };
        var device = new RecordingDevice();
        var player = Player(decoder, () => device);
        using var opened = new FailureRecorder(player);
        try
        {
            player.Open(path);
            player.Play();
            Assert.True(decoder.Called.Wait(SettleDeadline), "The decoder was never called.");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            player.Close();
            clock.Stop();

            Assert.True(clock.Elapsed < SettleDeadline, $"Close took {clock.Elapsed}.");
            Assert.Equal(0, device.OpenCount);
            File.Delete(path);
            Assert.False(File.Exists(path));
            Assert.Empty(opened.Messages);
        }
        finally
        {
            decoder.Gate!.Set();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void A_decoding_failure_raises_decode_failed_with_its_path_and_its_own_message()
    {
        var decoder = new StubDecoder(new PreviewDecodingException("The preview file is missing: gone.mp3."));
        var player = Player(decoder, () => new RecordingDevice());
        using var opened = new FailureRecorder(player);
        using var decode = new DecodeFailureRecorder(player);

        player.Open(@"C:\previews\gone.mp3");
        player.Play();

        Assert.True(decode.WaitForCount(1, SettleDeadline), "DecodeFailed never fired.");
        var expected = new List<(string Path, string Message)>
        {
            (@"C:\previews\gone.mp3", "The preview file is missing: gone.mp3."),
        };
        Assert.Equal(expected, decode.Failures);
        player.Close();
        Assert.Single(decode.Failures);
        // The caller repairs the cache from this event, so the decode failure is never also
        // reported as a playback failure.
        Assert.Empty(opened.Messages);
    }

    [Fact]
    public void A_missing_bundle_raises_open_failed_with_the_factorys_message()
    {
        var player = new WaveOutPreviewPlayer(
            () => throw new FfmpegUnavailableException("The bundled FFmpeg tools are missing: ffmpeg.exe."),
            () => new RecordingDevice());
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\sentence.mp3");
        player.Play();

        Assert.True(opened.WaitForCount(1, SettleDeadline), "OpenFailed never fired.");
        Assert.Equal(["The bundled FFmpeg tools are missing: ffmpeg.exe."], opened.Messages);
        player.Close();
    }

    [Fact]
    public void A_device_failure_raises_open_failed_as_a_sentence_about_the_device()
    {
        var player = new WaveOutPreviewPlayer(
            () => new StubDecoder(new DecodedPreviewAudio([0x01, 0x02])),
            () => throw new WaveOutDeviceException("waveOut open failed with code 6: no audio driver is installed."));
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\sentence.mp3");
        player.Play();

        Assert.True(opened.WaitForCount(1, SettleDeadline), "OpenFailed never fired.");
        Assert.Equal(
            ["The audio device could not play the preview: waveOut open failed with code 6: no audio driver is installed."],
            opened.Messages);
        player.Close();
    }

    [Fact]
    public void A_clip_open_writes_only_its_audio_window()
    {
        // 24 kHz mono 16-bit: one second is 48000 bytes. Ten seconds decode, clip plays [2s, 5s).
        var pcm = new byte[48000 * 10];
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = (byte)(i % 251);
        var decoder = new StubDecoder(new DecodedPreviewAudio(pcm));
        var device = new RecordingDevice();
        var player = Player(decoder, () => device);
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\chapter.mp3", 2.0, 3.0);
        player.Play();

        Assert.True(device.Written.Wait(SettleDeadline), "The clipped buffer never reached the device.");
        Assert.Equal(pcm.AsSpan(48000 * 2, 48000 * 3).ToArray(), device.WrittenBytes);
        player.Close();
        Assert.Empty(opened.Messages);
    }

    [Fact]
    public void Close_closes_an_opened_device_once_and_a_second_close_does_not_repeat()
    {
        var decoder = new StubDecoder(new DecodedPreviewAudio([0x01, 0x02]));
        var device = new RecordingDevice();
        var player = Player(decoder, () => device);
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\sentence.mp3");
        player.Play();
        Assert.True(device.Written.Wait(SettleDeadline), "The decoded buffer never reached the device.");

        player.Close();
        player.Close();

        Assert.Equal(1, device.CloseCount);
        Assert.Empty(opened.Messages);
    }

    [Fact]
    public void A_decode_that_arrives_after_close_never_opens_a_device()
    {
        var decoder = new StubDecoder(new DecodedPreviewAudio([0x01, 0x02])) { Gate = new ManualResetEventSlim(false) };
        var device = new RecordingDevice();
        var player = Player(decoder, () => device);
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\sentence.mp3");
        player.Play();
        Assert.True(decoder.Called.Wait(SettleDeadline), "The decoder was never called.");
        player.Close();
        decoder.Gate!.Set();
        Thread.Sleep(200);

        Assert.Equal(0, device.OpenCount);
        Assert.Empty(opened.Messages);
    }

    [Fact]
    public void An_open_with_spans_writes_them_in_order_with_exactly_300ms_of_silence_between()
    {
        var pcm = new byte[48000 * 10];
        for (int i = 0; i < pcm.Length; i += 2)
        {
            pcm[i] = 0xE8;
            pcm[i + 1] = 0x03;
        }
        var decoder = new StubDecoder(new DecodedPreviewAudio(pcm));
        var device = new RecordingDevice();
        var player = Player(decoder, () => device);
        using var opened = new FailureRecorder(player);

        player.Open(@"C:\previews\chapter.mp3", [new PreviewSpan(1.0, 1.0), new PreviewSpan(4.0, 1.0)]);
        player.Play();

        Assert.True(device.Written.Wait(SettleDeadline), "The span buffer never reached the device.");
        byte[] join = new byte[14400];
        byte[] expected =
        [
            .. pcm.AsSpan(48000, 48000).ToArray(),
            .. join,
            .. pcm.AsSpan(48000 * 4, 48000).ToArray(),
        ];
        Assert.Equal(expected, device.WrittenBytes);
        player.Close();
        Assert.Empty(opened.Messages);
    }

    [Fact]
    public void Playback_finished_raises_once_the_buffer_has_played()
    {
        var pcm = new byte[480];
        for (int i = 0; i < pcm.Length; i += 2)
        {
            pcm[i] = 0xE8;
            pcm[i + 1] = 0x03;
        }
        var player = Player(new StubDecoder(new DecodedPreviewAudio(pcm)), () => new RecordingDevice());
        using var finished = new ManualResetEventSlim(false);
        player.PlaybackFinished += finished.Set;

        player.Open(@"C:\previews\sentence.mp3");
        player.Play();

        Assert.True(finished.Wait(SettleDeadline), "PlaybackFinished never fired.");
        player.Close();
    }

    private static WaveOutPreviewPlayer Player(StubDecoder decoder, Func<IWaveOutDevice> deviceFactory) =>
        new(() => decoder, deviceFactory);

    /// <summary>A decoder seam stub: the caller supplies the result or the failure to deliver.</summary>
    private sealed class StubDecoder : IPreviewAudioDecoder
    {
        private readonly object _result;

        public StubDecoder(object result) => _result = result;

        public List<string> Paths { get; } = [];

        public int ThreadId { get; private set; }

        /// <summary>Set when the test wants the decode to hold until the test releases it.</summary>
        public ManualResetEventSlim? Gate { get; init; }

        public ManualResetEventSlim Called { get; } = new(false);

        public DecodedPreviewAudio Decode(string path, CancellationToken cancellation)
        {
            ThreadId = Environment.CurrentManagedThreadId;
            lock (Paths)
                Paths.Add(path);
            Called.Set();
            Gate?.Wait(cancellation);
            cancellation.ThrowIfCancellationRequested();
            return _result switch
            {
                DecodedPreviewAudio audio => audio,
                Exception failure => throw failure,
                _ => throw new InvalidOperationException("The stub decoder has no result."),
            };
        }
    }

    /// <summary>A device seam stub: it records the format, the buffer, and the close count.</summary>
    private sealed class RecordingDevice : IWaveOutDevice
    {
        public (int SampleRateHz, int Channels, short BitsPerSample)? OpenedFormat { get; private set; }

        public byte[]? WrittenBytes { get; private set; }

        public int OpenCount { get; private set; }

        public int CloseCount { get; private set; }

        public ManualResetEventSlim Written { get; } = new(false);

        public void Open(int sampleRateHz, int channels, short bitsPerSample)
        {
            OpenCount++;
            OpenedFormat = (sampleRateHz, channels, bitsPerSample);
        }

        public void Write(byte[] pcm)
        {
            WrittenBytes = pcm;
            Written.Set();
        }

        public void Close() => CloseCount++;

        public void Dispose() => Close();
    }

    /// <summary>Collects the user-visible failure text the player raises on a background thread.</summary>
    private sealed class FailureRecorder : IDisposable
    {
        private readonly List<string> _messages = [];

        private readonly IPreviewPlayer _player;

        private readonly ManualResetEventSlim _raised = new(false);

        public FailureRecorder(IPreviewPlayer player)
        {
            _player = player;
            _player.OpenFailed += Add;
        }

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_messages)
                    return [.. _messages];
            }
        }

        public bool WaitForCount(int count, TimeSpan timeout)
        {
            long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            while (Environment.TickCount64 < deadline)
            {
                lock (_messages)
                {
                    if (_messages.Count >= count)
                        return true;
                }
                _raised.Wait(10);
            }
            return false;
        }

        public void Dispose() => _player.OpenFailed -= Add;

        private void Add(string message)
        {
            lock (_messages)
                _messages.Add(message);
            _raised.Set();
        }
    }

    /// <summary>Collects the path and message the player's decode-failure event carries on a background thread.</summary>
    private sealed class DecodeFailureRecorder : IDisposable
    {
        private readonly List<(string Path, string Message)> _failures = [];

        private readonly IPreviewPlayer _player;

        private readonly ManualResetEventSlim _raised = new(false);

        public DecodeFailureRecorder(IPreviewPlayer player)
        {
            _player = player;
            _player.DecodeFailed += Add;
        }

        public IReadOnlyList<(string Path, string Message)> Failures
        {
            get
            {
                lock (_failures)
                    return [.. _failures];
            }
        }

        public bool WaitForCount(int count, TimeSpan timeout)
        {
            long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            while (Environment.TickCount64 < deadline)
            {
                lock (_failures)
                {
                    if (_failures.Count >= count)
                        return true;
                }
                _raised.Wait(10);
            }
            return false;
        }

        public void Dispose() => _player.DecodeFailed -= Add;

        private void Add(string path, string message)
        {
            lock (_failures)
                _failures.Add((path, message));
            _raised.Set();
        }
    }
}
