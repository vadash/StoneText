using System.Globalization;

namespace StoneText.App.Conversion;

/// <summary>
/// The fixed-order audio processing chain as one FFmpeg audio-filter string. The order matches
/// the panel the edgetts reference ported: EQ, De-Ess, Compressor, Silence removal, Normalize,
/// Fade-In. Empty when every toggle is off so the export skips the second pass entirely.
/// Silence removal trims only the leading block: any nonzero stop side deletes every silence
/// period longer than the trailing keep anywhere in the stream, which would eat deliberate seam
/// gaps, so the stop side stays off and trailing provider silence survives intact.
/// </summary>
internal static class AudioChainFilter
{
    public static string Build(OutputPolicy policy, double gapSeconds)
    {
        var filters = new List<string>();
        if (policy.EqualizerEnabled)
        {
            filters.Add("highpass=f=80");
            filters.Add("equalizer=f=6000:t=q:w=2.5:g=-2");
            filters.Add("lowpass=f=11000");
        }
        if (policy.DeEsserEnabled)
            filters.Add("deesser=i=0.25:m=0.4:f=0.5:s=0.4");
        if (policy.CompressorEnabled)
            filters.Add("acompressor=threshold=0.12589:ratio=3:attack=5:release=150:makeup=1.0");
        if (policy.SilenceRemovalEnabled)
        {
            double stopSilence = Math.Max(0.3, gapSeconds);
            filters.Add(
                "silenceremove=start_periods=1:start_silence=0.75:start_threshold=-40dB:detection=rms"
                + ":stop_periods=0:stop_silence="
                + stopSilence.ToString(CultureInfo.InvariantCulture)
                + ":stop_threshold=-40dB");
        }
        if (policy.NormalizeEnabled)
            filters.Add("loudnorm=I=-20:LRA=7:TP=-1.0:");
        if (policy.FadeInEnabled)
            filters.Add("afade=t=in:ss=0:d=0.1");
        return string.Join(",", filters);
    }
}
