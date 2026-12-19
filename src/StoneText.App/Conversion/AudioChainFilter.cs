using System.Globalization;
using System.Text.Json;

namespace StoneText.App.Conversion;

/// <summary>The measured values FFmpeg's loudnorm prints in JSON for its first analysis pass.</summary>
internal sealed record LoudnormMeasurement(
    double InputIntegrated,
    double InputTruePeak,
    double InputRange,
    double InputThreshold,
    double TargetOffset)
{
    /// <summary>
    /// Reads loudnorm's JSON summary from FFmpeg stderr, or returns null when the summary is
    /// missing, malformed, or holds a non-finite value such as pure silence's <c>-inf</c>.
    /// </summary>
    public static LoudnormMeasurement? TryParse(string standardError)
    {
        if (string.IsNullOrEmpty(standardError))
            return null;
        int key = standardError.IndexOf("\"input_i\"", StringComparison.Ordinal);
        if (key < 0)
            return null;
        int open = standardError.LastIndexOf('{', key);
        int close = standardError.IndexOf('}', key);
        if (open < 0 || close < open)
            return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(standardError[open..(close + 1)]);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryReadNumber(root, "input_i", out double integrated)
                || !TryReadNumber(root, "input_tp", out double truePeak)
                || !TryReadNumber(root, "input_lra", out double range)
                || !TryReadNumber(root, "input_thresh", out double threshold)
                || !TryReadNumber(root, "target_offset", out double offset))
            {
                return null;
            }
            return new LoudnormMeasurement(integrated, truePeak, range, threshold, offset);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryReadNumber(JsonElement root, string name, out double value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out JsonElement element))
            return false;
        string? raw = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
        return raw is not null
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }
}

/// <summary>
/// The fixed-order audio processing chain as one FFmpeg audio-filter string. The order matches
/// EQ, De-Ess, Compressor, Normalize, Fade-In. Empty when every remaining toggle is off so the
/// export skips the chain pass; silence removal trims chunk edges inside the per-chunk filter
/// graph, not on the concatenated part chain. Normalize emits single-pass loudnorm by default
/// and inserts the measured linear values when a two-pass measurement is supplied.
/// </summary>
internal static class AudioChainFilter
{
    private const string FadeIn = "afade=t=in:ss=0:d=0.015";

    public static string Build(OutputPolicy policy)
    {
        var filters = new List<string>();
        AddBeforeNormalize(policy, filters);
        if (policy.NormalizeEnabled)
            filters.Add(LoudnormFilter(policy.TargetLoudnessLufs));
        AddAfterNormalize(policy, filters);
        return string.Join(",", filters);
    }

    public static string Build(OutputPolicy policy, LoudnormMeasurement measurement)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        var filters = new List<string>();
        AddBeforeNormalize(policy, filters);
        if (policy.NormalizeEnabled)
            filters.Add(LoudnormLinearFilter(policy.TargetLoudnessLufs, measurement));
        AddAfterNormalize(policy, filters);
        return string.Join(",", filters);
    }

    public static string BuildBeforeNormalize(OutputPolicy policy)
    {
        var filters = new List<string>();
        AddBeforeNormalize(policy, filters);
        return string.Join(",", filters);
    }

    public static string BuildAfterNormalize(OutputPolicy policy)
    {
        var filters = new List<string>();
        AddAfterNormalize(policy, filters);
        return string.Join(",", filters);
    }

    public static string LoudnormFilter(double targetLoudnessLufs) =>
        $"loudnorm=I={FormatNumber(targetLoudnessLufs)}:LRA=7:TP=-1.0";

    public static string LoudnormAnalysisFilter(double targetLoudnessLufs) =>
        LoudnormFilter(targetLoudnessLufs) + ":print_format=json";

    public static string LoudnormLinearFilter(double targetLoudnessLufs, LoudnormMeasurement measurement) =>
        LoudnormFilter(targetLoudnessLufs)
        + $":measured_I={FormatNumber(measurement.InputIntegrated)}"
        + $":measured_TP={FormatNumber(measurement.InputTruePeak)}"
        + $":measured_LRA={FormatNumber(measurement.InputRange)}"
        + $":measured_thresh={FormatNumber(measurement.InputThreshold)}"
        + $":offset={FormatNumber(measurement.TargetOffset)}"
        + ":linear=true";

    private static void AddBeforeNormalize(OutputPolicy policy, List<string> filters)
    {
        if (policy.EqualizerEnabled)
        {
            filters.Add("highpass=f=80");
            filters.Add("equalizer=f=6000:t=q:w=2.5:g=-1.5");
        }
        if (policy.DeEsserEnabled)
            filters.Add("deesser=i=0.25:m=0.4:f=0.5:s=0.4");
        if (policy.CompressorEnabled)
            filters.Add("acompressor=threshold=-18dB:ratio=2.2:attack=10:release=180:makeup=2dB");
    }

    private static void AddAfterNormalize(OutputPolicy policy, List<string> filters)
    {
        if (policy.FadeInEnabled)
            filters.Add(FadeIn);
    }

    private static string FormatNumber(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}
