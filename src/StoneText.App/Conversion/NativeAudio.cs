using StoneText.App.Speech;

namespace StoneText.App.Conversion;

/// <summary>The measured shape of one native output: the container it really is, its duration
/// from the container's own header or frame chain, and the format facts the container states.
/// A container with no bitrate, such as PCM WAV, reports a null bitrate.</summary>
internal sealed record NativeAudioInfo(
    string Container,
    double DurationSeconds,
    int SampleRateHz,
    int Channels,
    int? TargetBitrateBps,
    int? BitsPerSample);

/// <summary>
/// The one native-audio measurer: it dispatches on the container the provider declared, so a chunk
/// is measured as the format its provider writes rather than as one container assumed for every
/// provider. An unknown container is a visible failure, never a guess, and the measured shape must
/// equal the declared format — a provider that writes something else is a synthesis failure.
/// </summary>
internal static class NativeAudio
{
    /// <summary>The containers this measurer understands, which are the only ones a chunk may record.</summary>
    public static readonly IReadOnlyList<string> Containers = [NativeMp3Audio.Container, NativeWavAudio.Container];

    public static NativeAudioInfo Measure(string path, TtsAudioFormat expected) =>
        DescribeOrThrow(TryMeasure(path, expected, out string? reason), reason, path, expected);

    /// <summary>Measures the file, or returns null with a reason naming the disagreement.</summary>
    public static NativeAudioInfo? TryMeasure(string path, TtsAudioFormat expected, out string? reason)
    {
        NativeAudioInfo? measured = expected.Container switch
        {
            NativeMp3Audio.Container => NativeMp3Audio.TryMeasure(path, expected, out reason),
            NativeWavAudio.Container => NativeWavAudio.TryMeasure(path, expected, out reason),
            _ => UnknownContainer(expected, out reason),
        };
        if (measured is null)
            return null;
        if (!string.Equals(measured.Container, expected.Container, StringComparison.Ordinal))
        {
            reason = $"The native output is the {measured.Container} container, not the declared '{expected.Container}'.";
            return null;
        }
        return measured;
    }

    /// <summary>Whether a measured native output is exactly the given format's shape.</summary>
    public static bool MatchesFormat(TtsAudioFormat expected, NativeAudioInfo measured) =>
        string.Equals(measured.Container, expected.Container, StringComparison.Ordinal)
        && measured.SampleRateHz == expected.SampleRateHz
        && measured.Channels == expected.Channels
        && measured.TargetBitrateBps == expected.TargetBitrateBps
        && (expected.BitsPerSample is not { } bits || measured.BitsPerSample == bits);

    /// <summary>The synthesis failure text for a native output that is not the declared format.</summary>
    public static string DescribeFormatMismatch(TtsAudioFormat expected, NativeAudioInfo measured) =>
        $"The native output is {measured.SampleRateHz} Hz, {measured.Channels} channel(s), "
        + (measured.TargetBitrateBps is { } bitrate ? $"{bitrate} bps" : "no bitrate")
        + $" in the {measured.Container} container, but the chunk records '{expected.Profile}'.";

    private static NativeAudioInfo DescribeOrThrow(
        NativeAudioInfo? measured, string? reason, string path, TtsAudioFormat expected) =>
        measured ?? throw new InvalidNativeAudioException(
            reason ?? $"Not a native {expected.Profile} file: {path}");

    private static NativeAudioInfo? UnknownContainer(TtsAudioFormat expected, out string? reason)
    {
        reason = $"The native container '{expected.Container}' cannot be measured; "
            + $"the measured containers are {string.Join(", ", Containers)}.";
        return null;
    }
}
