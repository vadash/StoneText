namespace StoneText.App.Conversion;

/// <summary>A frozen output policy that cannot be honored; the conversion fails visibly instead of re-encoding.</summary>
internal sealed class InvalidOutputPolicyException(string message) : Exception(message);

/// <summary>
/// The one gate over the frozen Opus output policy. Bitrate, compression level, and the two speech
/// gaps come from the conversion snapshot and never from live configuration, so a mid-conversion config edit cannot
/// change a running or resumed conversion. Values are validated against the bundled libopus
/// mono/VBR wrapper ranges; an invalid frozen value is a visible failure, never a silent
/// re-encode with defaults or a fallback.
/// </summary>
internal static class OpusExportPolicy
{
    public static void RequireValid(OutputPolicy policy)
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
        Require(
            policy.SentenceGapMs >= OutputPolicy.MinimumGapMs
            && policy.SentenceGapMs <= OutputPolicy.MaximumGapMs,
            $"sentence gap {policy.SentenceGapMs} ms",
            $"{OutputPolicy.MinimumGapMs}-{OutputPolicy.MaximumGapMs} ms");
        Require(
            policy.ParagraphGapMs >= OutputPolicy.MinimumGapMs
            && policy.ParagraphGapMs <= OutputPolicy.MaximumGapMs,
            $"paragraph gap {policy.ParagraphGapMs} ms",
            $"{OutputPolicy.MinimumGapMs}-{OutputPolicy.MaximumGapMs} ms");
        Require(policy.NamingScheme == OutputPolicy.NumericNamingScheme,
            $"naming scheme '{policy.NamingScheme}'", OutputPolicy.NumericNamingScheme);
        Require(policy.NamingWidth >= OutputPolicy.NumericNamingWidth,
            $"naming width {policy.NamingWidth}", $"at least {OutputPolicy.NumericNamingWidth} digits");
        Require(policy.ChapterStep == OutputPolicy.NamingChapterStep,
            $"chapter step {policy.ChapterStep}", OutputPolicy.NamingChapterStep.ToString());
    }

    /// <summary>
    /// The part identity recorded beside each output: every frozen value that shaped the encode.
    /// A resumed conversion never reallocates a recorded part against a different identity.
    /// </summary>
    public static string Identity(OutputPolicy policy) =>
        $"{policy.Container}/{policy.RateControl}/{policy.Channels}/{policy.NominalBitrateBps}bps"
        + $"/level-{policy.CompressionLevel}/gap-{policy.SentenceGapMs}-{policy.ParagraphGapMs}"
        + $"/{policy.NamingScheme}-{policy.NamingWidth}-{policy.ChapterStep}";

    private static void Require(bool condition, string actual, string expected)
    {
        if (condition)
            return;
        throw new InvalidOutputPolicyException(
            $"The frozen output policy is invalid: {actual} is outside the required {expected}. "
            + "The conversion is not re-encoded with defaults; discard it and restart with valid settings.");
    }
}
