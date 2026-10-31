namespace StoneText.App.Phonon;

/// <summary>The outcome of asking the machine for its GPU compute capability.</summary>
internal enum ComputeCapabilityProbeStatus
{
    /// <summary>The tool answered with one readable major.minor capability.</summary>
    Reported,

    /// <summary>The tool is not installed on this machine.</summary>
    Missing,

    /// <summary>The tool started but did not exit successfully.</summary>
    Failed,

    /// <summary>The tool did not answer within the deadline and was terminated.</summary>
    TimedOut,

    /// <summary>The tool exited successfully without printing a capability.</summary>
    NoValue,

    /// <summary>The tool printed a line that is not a major.minor capability.</summary>
    Malformed,
}

/// <summary>
/// One capability answer and the evidence behind it. <see cref="Evidence"/> holds the raw line for
/// <see cref="ComputeCapabilityProbeStatus.Malformed"/> and the failure detail for
/// <see cref="ComputeCapabilityProbeStatus.Failed"/>, so the provider can quote what it saw. It is
/// empty for every other status.
/// </summary>
internal readonly record struct ComputeCapabilityProbeResult(
    ComputeCapabilityProbeStatus Status, Version? Capability, string Evidence);

/// <summary>
/// The seam one bounded capability question goes through. The provider asks at most once per
/// instance, and only for the CUDA device mode, so the probe does no work on the CPU path.
/// </summary>
internal interface IComputeCapabilityProbe
{
    /// <summary>Answers once, giving up at <paramref name="deadline"/>.</summary>
    ComputeCapabilityProbeResult Probe(TimeSpan deadline);
}
