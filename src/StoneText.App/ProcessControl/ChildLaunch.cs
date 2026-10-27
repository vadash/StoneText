namespace StoneText.App.ProcessControl;

/// <summary>CPU priority class a child is launched at.</summary>
public enum ChildCpuPriority
{
    /// <summary>Normal: the child competes with the UI on equal terms.</summary>
    Normal,

    /// <summary>Below normal: the child yields the CPU to everything the user is doing.</summary>
    BelowNormal,
}

/// <summary>IO priority level a child is launched at.</summary>
public enum ChildIoPriority
{
    /// <summary>Normal: the child's reads and writes queue beside the UI's.</summary>
    Normal,

    /// <summary>Very low: the child's disk work yields to every normal request.</summary>
    VeryLow,
}

/// <summary>
/// The scheduling class a child starts in, applied while it is still suspended and read back
/// before it may run. Two named classes exist rather than a tunable: what a child is for decides
/// its class, and nothing in the app wants a third answer.
/// </summary>
public sealed record ChildLaunchAttributes(ChildCpuPriority Cpu, ChildIoPriority Io)
{
    /// <summary>Normal class and level: the analysis worker, which is the app's own work.</summary>
    public static ChildLaunchAttributes Normal { get; } = new(ChildCpuPriority.Normal, ChildIoPriority.Normal);

    /// <summary>Below-normal class and very-low level: every TTS and FFmpeg child.</summary>
    public static ChildLaunchAttributes Low { get; } = new(ChildCpuPriority.BelowNormal, ChildIoPriority.VeryLow);
}

/// <summary>
/// A child could not be started at the scheduling class it was asked for. The child is terminated
/// while still suspended, so the failure is the whole outcome: nothing ran at the wrong class.
/// </summary>
public sealed class ChildLaunchException(string message, Exception? innerException = null) :
    Exception(message, innerException);
