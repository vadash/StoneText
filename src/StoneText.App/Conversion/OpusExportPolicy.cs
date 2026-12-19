using System.Globalization;

namespace StoneText.App.Conversion;

/// <summary>A frozen output policy that cannot be honored; the conversion fails visibly instead of re-encoding.</summary>
internal sealed class InvalidOutputPolicyException(string message) : Exception(message);

/// <summary>
/// The one gate over the frozen Opus output policy. Bitrate, compression level, and the speech
/// gaps come from the conversion snapshot and never from live configuration, so a mid-conversion
/// config edit cannot change a running or resumed conversion. Values are validated against the
/// bundled libopus mono/VBR wrapper ranges; an invalid frozen value is a visible failure, never a
/// silent re-encode with defaults or a fallback.
/// </summary>
internal static class OpusExportPolicy
{
    public static void RequireValid(OutputPolicy policy)
    {
        Require(policy.Container is OutputPolicy.OpusContainer or OutputPolicy.M4bContainer,
            $"container '{policy.Container}'", $"'{OutputPolicy.OpusContainer}' or '{OutputPolicy.M4bContainer}'");
        string expectedRateControl = policy.IsM4bAac ? OutputPolicy.CbrRateControl : OutputPolicy.VbrRateControl;
        Require(policy.RateControl == expectedRateControl,
            $"rate control '{policy.RateControl}'", expectedRateControl);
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
        Require(
            policy.ChapterGapMs >= OutputPolicy.MinimumGapMs
            && policy.ChapterGapMs <= OutputPolicy.MaximumChapterGapMs,
            $"chapter gap {policy.ChapterGapMs} ms",
            $"{OutputPolicy.MinimumGapMs}-{OutputPolicy.MaximumChapterGapMs} ms");
        Require(
            policy.HeadingGapMs >= OutputPolicy.MinimumGapMs
            && policy.HeadingGapMs <= OutputPolicy.MaximumHeadingGapMs,
            $"heading gap {policy.HeadingGapMs} ms",
            $"{OutputPolicy.MinimumGapMs}-{OutputPolicy.MaximumHeadingGapMs} ms");
        Require(
            policy.SceneBreakGapMs >= OutputPolicy.MinimumGapMs
            && policy.SceneBreakGapMs <= OutputPolicy.MaximumSceneBreakGapMs,
            $"scene break gap {policy.SceneBreakGapMs} ms",
            $"{OutputPolicy.MinimumGapMs}-{OutputPolicy.MaximumSceneBreakGapMs} ms");
        Require(policy.RoleSwitchGapMs >= OutputPolicy.MinimumGapMs
            && policy.RoleSwitchGapMs <= OutputPolicy.MaximumGapMs,
            $"role switch gap {policy.RoleSwitchGapMs} ms",
            $"{OutputPolicy.MinimumGapMs}-{OutputPolicy.MaximumGapMs} ms");
        Require(
            double.IsFinite(policy.TargetLoudnessLufs)
            && policy.TargetLoudnessLufs >= OutputPolicy.MinimumTargetLoudnessLufs
            && policy.TargetLoudnessLufs <= OutputPolicy.MaximumTargetLoudnessLufs,
            $"target loudness {policy.TargetLoudnessLufs} LUFS",
            $"{OutputPolicy.MinimumTargetLoudnessLufs}-{OutputPolicy.MaximumTargetLoudnessLufs} LUFS");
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
/// The six chain flags ride the same string when any effect is on; chain-off keeps today's
/// identity, so recorded parts from before the chain reuse byte-identically, and any toggle
/// flip forces a re-encode. A zero chapter, heading, scene-break, or role-switch gap likewise
/// keeps the identity from before that gap existed, so recorded parts from an older checkpoint
/// still match; any nonzero gap is part of the identity and forces a re-encode. Per-chunk
/// leveling appends its own suffix when on, so leveled parts never mix with un-leveled ones while
/// old checkpoints without the toggle keep their exact historical identity. A target loudness
/// other than the legacy -20 LUFS appends its own suffix, while old checkpoints without the
/// target keep -20 LUFS and their exact historical identity.
/// </summary>
    public static string Identity(OutputPolicy policy) =>
        $"{policy.Container}/{policy.RateControl}/{policy.Channels}/{policy.NominalBitrateBps}bps"
        + $"/level-{policy.CompressionLevel}/gap-{policy.SentenceGapMs}-{policy.ParagraphGapMs}"
        + $"{ChapterGapSuffix(policy)}{HeadingGapSuffix(policy)}{SceneBreakGapSuffix(policy)}"
        + $"{RoleSwitchGapSuffix(policy)}"
        + $"/{policy.NamingScheme}-{policy.NamingWidth}-{policy.ChapterStep}{ChainSuffix(policy)}"
        + $"{LevelingSuffix(policy)}{TargetLoudnessSuffix(policy)}";

    private static string ChapterGapSuffix(OutputPolicy policy) =>
        policy.ChapterGapMs == 0 ? "" : $"-{policy.ChapterGapMs}";

    private static string HeadingGapSuffix(OutputPolicy policy) =>
        policy.HeadingGapMs == 0 ? "" : $"-heading-{policy.HeadingGapMs}";

    private static string SceneBreakGapSuffix(OutputPolicy policy) =>
        policy.SceneBreakGapMs == 0 ? "" : $"-scene-{policy.SceneBreakGapMs}";

    private static string RoleSwitchGapSuffix(OutputPolicy policy) =>
        policy.RoleSwitchGapMs == 0 ? "" : $"-role-{policy.RoleSwitchGapMs}";

    private static string LevelingSuffix(OutputPolicy policy) =>
        policy.PerChunkLevelingEnabled ? "/level-chunk" : "";

    private static string TargetLoudnessSuffix(OutputPolicy policy) =>
        policy.TargetLoudnessLufs == OutputPolicy.LegacyTargetLoudnessLufs
            ? ""
            : $"/lufs-{policy.TargetLoudnessLufs.ToString("0.###", CultureInfo.InvariantCulture)}";

    private static string ChainSuffix(OutputPolicy policy)
    {
        if (!policy.EqualizerEnabled
            && !policy.DeEsserEnabled
            && !policy.CompressorEnabled
            && !policy.SilenceRemovalEnabled
            && !policy.NormalizeEnabled
            && !policy.FadeInEnabled)
        {
            return "";
        }
        return string.Concat(
            "/chain-",
            policy.EqualizerEnabled ? "1" : "0",
            policy.DeEsserEnabled ? "1" : "0",
            policy.CompressorEnabled ? "1" : "0",
            policy.SilenceRemovalEnabled ? "1" : "0",
            policy.NormalizeEnabled ? "1" : "0",
            policy.FadeInEnabled ? "1" : "0");
    }

    private static void Require(bool condition, string actual, string expected)
    {
        if (condition)
            return;
        throw new InvalidOutputPolicyException(
            $"The frozen output policy is invalid: {actual} is outside the required {expected}. "
            + "The conversion is not re-encoded with defaults; discard it and restart with valid settings.");
    }
}
