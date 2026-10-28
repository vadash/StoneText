namespace StoneText.App.Audio;

/// <summary>
/// The playback device seam the preview player drives: one format opened, one whole buffer
/// written, one close. The production binding is <see cref="WinmmWaveOutDevice"/>; the player
/// tests bind a fake so no sound device is touched. This is test-seam design, not product
/// abstraction.
/// </summary>
internal interface IWaveOutDevice : IDisposable
{
    /// <summary>
    /// Opens the device for one uncompressed PCM format. A failure leaves no device handle open
    /// and throws <see cref="WaveOutDeviceException"/>; <see cref="Close"/> stays safe either way.
    /// </summary>
    void Open(int sampleRateHz, int channels, short bitsPerSample);

    /// <summary>
    /// Hands the whole buffer to the device, which plays it and returns the buffer after the
    /// last sample. One buffer per opened device, because the player writes a preview once.
    /// </summary>
    void Write(byte[] pcm);

    /// <summary>
    /// Stops playback, waits for the device to return the buffer, releases the buffer pin, and
    /// closes the device handle. Idempotent, and a second call never throws.
    /// </summary>
    void Close();
}

/// <summary>One playback device that could not open, write, or close; the message names the reason.</summary>
internal sealed class WaveOutDeviceException(string message, Exception? innerException = null)
    : Exception(message, innerException);
