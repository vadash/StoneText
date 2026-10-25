namespace StoneText.App.Conversion;

/// <summary>A frozen output policy that cannot be honored; the conversion fails visibly instead of re-encoding.</summary>
internal sealed class InvalidOutputPolicyException(string message) : Exception(message);

/// <summary>
/// The one gate over the frozen Opus output policy. Bitrate and compression level come from the
/// conversion snapshot and never from live configuration, so a mid-conversion config edit cannot
/// change a running or resumed conversion. Values are validated against the bundled libopus
/// mono/VBR wrapper ranges; an invalid frozen value is a visible failure, never a silent
/// re-encode with defaults or a fallback.
/// </summary>
internal static class OpusExportPolicy
{
    public static void RequireValid(SnapshotOutputPolicy policy)
    {
        Require(policy.Container == OutputPolicy.OpusContainer,
            $"container '{policy.Container}'", OutputPolicy.OpusContainer);
        Require(policy.RateControl == OutputPolicy.VbrRateControl,
            $"rate control '{policy.RateControl}'", OutputPolicy.VbrRateControl);
        Require(policy.Channels == OutputPolicy.MonoChannels,
            $"channel layout '{policy.Channels}'", OutputPolicy.MonoChannels);
        Require(
            policy.NominalBitrateBps >= OutputPolicy.MinimumBitrateBps
            && policy.NominalBitrateBps <= OutputPolicy.MaximumBitrateBps,
            $"nominal bitrate {policy.NominalBitrateBps} bit/s",
            $"{OutputPolicy.MinimumBitrateBps}-{OutputPolicy.MaximumBitrateBps} bit/s");
        Require(
            policy.CompressionLevel >= OutputPolicy.MinimumCompressionLevel
            && policy.CompressionLevel <= OutputPolicy.MaximumCompressionLevel,
            $"compression level {policy.CompressionLevel}",
            $"{OutputPolicy.MinimumCompressionLevel}-{OutputPolicy.MaximumCompressionLevel}");
        Require(policy.Naming.Scheme == OutputPolicy.NumericNamingScheme,
            $"naming scheme '{policy.Naming.Scheme}'", OutputPolicy.NumericNamingScheme);
        Require(policy.Naming.Width >= OutputPolicy.NumericNamingWidth,
            $"naming width {policy.Naming.Width}", $"at least {OutputPolicy.NumericNamingWidth} digits");
        Require(policy.Naming.ChapterStep == OutputPolicy.NamingChapterStep,
            $"chapter step {policy.Naming.ChapterStep}", OutputPolicy.NamingChapterStep.ToString());
    }

    /// <summary>
    /// The part identity recorded beside each output: every frozen value that shaped the encode.
    /// A resumed conversion never reallocates a recorded part against a different identity.
    /// </summary>
    public static string Identity(SnapshotOutputPolicy policy) =>
        $"{policy.Container}/{policy.RateControl}/{policy.Channels}/{policy.NominalBitrateBps}bps"
        + $"/level-{policy.CompressionLevel}/{policy.Naming.Scheme}-{policy.Naming.Width}-{policy.Naming.ChapterStep}";

    private static void Require(bool condition, string actual, string expected)
    {
        if (condition)
            return;
        throw new InvalidOutputPolicyException(
            $"The frozen output policy is invalid: {actual} is outside the required {expected}. "
            + "The conversion is not re-encoded with defaults; discard it and restart with valid settings.");
    }
}
