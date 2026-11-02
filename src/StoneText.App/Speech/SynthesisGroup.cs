namespace StoneText.App.Speech;

/// <summary>
/// The dispatch group a provider synthesizes in: online-required providers form their own group,
/// local providers on the CUDA device form the GPU group, and every other local provider forms
/// the CPU group. Groups advance at the same time; inside a group one provider runs at a time.
/// </summary>
public enum SynthesisGroup
{
    /// <summary>A provider that needs the network, so it never shares a device with a local one.</summary>
    Online,

    /// <summary>A local provider that runs on the CPU device.</summary>
    Cpu,

    /// <summary>A local provider that runs on the CUDA device.</summary>
    Gpu,
}

/// <summary>The rules that derive a provider's dispatch group from what it declares.</summary>
public static class SynthesisGroups
{
    /// <summary>The device mode a local provider declares when it runs on the GPU.</summary>
    public const string CudaDevice = "cuda";

    /// <summary>
    /// The group of a wired provider: online-required goes to the online group, a local provider
    /// whose device mode is CUDA goes to the GPU group, and every other local provider goes to
    /// the CPU group.
    /// </summary>
    public static SynthesisGroup Of(TtsProviderDescription description) =>
        description.OnlineRequired
            ? SynthesisGroup.Online
            : OfDevice(description.Device);

    /// <summary>
    /// The group of a frozen section whose provider is no longer in the registry: a null device
    /// was an online provider, a CUDA device is the GPU group, and everything else is the CPU
    /// group.
    /// </summary>
    public static SynthesisGroup OfDevice(string? device)
    {
        if (device is null)
            return SynthesisGroup.Online;
        return string.Equals(device, CudaDevice, StringComparison.OrdinalIgnoreCase)
            ? SynthesisGroup.Gpu
            : SynthesisGroup.Cpu;
    }
}

/// <summary>
/// The largest request width each dispatch group runs with, one entry per group. A group with no
/// participating provider has width zero, so the total is the number of requests the run may
/// have in flight at once.
/// </summary>
public sealed record SynthesisGroupWidths(int Online, int Cpu, int Gpu)
{
    /// <summary>The run's overall request width, the sum of the three group widths.</summary>
    public int Total => Online + Cpu + Gpu;

    /// <summary>No group has a provider, so the run has no request in flight.</summary>
    public static SynthesisGroupWidths None { get; } = new(0, 0, 0);
}
