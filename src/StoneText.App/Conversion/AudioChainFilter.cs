namespace StoneText.App.Conversion;

/// <summary>
/// The fixed-order audio processing chain as one FFmpeg audio-filter string. The order matches
/// the panel the edgetts reference ported: EQ, De-Ess, Compressor, Normalize, Fade-In. Empty when
/// every remaining toggle is off so the export skips the chain pass; silence removal trims chunk
/// edges inside the per-chunk filter graph, not on the concatenated part chain.
/// </summary>
internal static class AudioChainFilter
{
    public static string Build(OutputPolicy policy)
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
        if (policy.NormalizeEnabled)
            filters.Add("loudnorm=I=-20:LRA=7:TP=-1.0:");
        if (policy.FadeInEnabled)
            filters.Add("afade=t=in:ss=0:d=0.1");
        return string.Join(",", filters);
    }
}
