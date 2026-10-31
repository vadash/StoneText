using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The CUDA device mode's capability guard, observed only through the provider seam. A machine
/// below the kernel floor must report unavailable with the floor and the value it found, before any
/// child launches; the CPU mode never asks the question at all.
/// </summary>
public sealed class PhononComputeCapabilityTests
{
    [Fact]
    public void A_capability_below_the_floor_is_unavailable_and_names_the_floor_and_the_value()
    {
        PhononProvider provider = CudaProvider(Reported(new Version(7, 5)));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Equal(
            "The CUDA Phonon runtime needs compute capability 8.0 or newer; this machine reports 7.5.",
            description.AvailabilityReason);
    }

    [Fact]
    public void A_capability_at_the_floor_is_available()
    {
        TtsProviderDescription description = CudaProvider(Reported(new Version(8, 0))).Describe();

        Assert.True(description.Available);
        Assert.Null(description.AvailabilityReason);
    }

    [Fact]
    public void A_capability_above_the_floor_is_available()
    {
        TtsProviderDescription description = CudaProvider(Reported(new Version(9, 0))).Describe();

        Assert.True(description.Available);
        Assert.Null(description.AvailabilityReason);
    }

    [Fact]
    public void A_missing_probe_is_unavailable_and_names_nvidia_smi()
    {
        PhononProvider provider = CudaProvider(new ScriptedCapabilityProbe(new ComputeCapabilityProbeResult(
            ComputeCapabilityProbeStatus.Missing, null, "")));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("nvidia-smi", description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_malformed_probe_is_unavailable_and_quotes_the_raw_evidence()
    {
        PhononProvider provider = CudaProvider(new ScriptedCapabilityProbe(new ComputeCapabilityProbeResult(
            ComputeCapabilityProbeStatus.Malformed, null, "N/A")));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("'N/A'", description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_timed_out_probe_is_unavailable_and_says_it_did_not_answer()
    {
        PhononProvider provider = CudaProvider(new ScriptedCapabilityProbe(new ComputeCapabilityProbeResult(
            ComputeCapabilityProbeStatus.TimedOut, null, "")));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("did not answer", description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_probe_with_no_value_is_unavailable_and_says_no_capability_was_reported()
    {
        PhononProvider provider = CudaProvider(new ScriptedCapabilityProbe(new ComputeCapabilityProbeResult(
            ComputeCapabilityProbeStatus.NoValue, null, "")));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("no compute capability", description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_probe_is_unavailable_and_quotes_the_failure()
    {
        PhononProvider provider = CudaProvider(new ScriptedCapabilityProbe(new ComputeCapabilityProbeResult(
            ComputeCapabilityProbeStatus.Failed, null, "exit code 3")));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("exit code 3", description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Synthesis_below_the_floor_is_provider_unavailable_before_any_child()
    {
        // The scratch executable cannot run a real runtime, so a launched child would surface a
        // different failure; the capability reason is what proves the child never started.
        string root = PhononProviderTests.CudaRuntime();
        var provider = new PhononProvider(
            CudaOptions(root), Reported(new Version(7, 5)));
        string reason = provider.Describe().AvailabilityReason!;

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("phonon", "us-female"), "Hello.", Destination()),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Equal(reason, failure.Message);
    }

    [Fact]
    public void The_cpu_mode_never_asks_the_capability_question()
    {
        var probe = Reported(new Version(7, 5));
        var provider = new PhononProvider(PhononProviderTests.Options(PhononProviderTests.Runtime()), probe);

        TtsProviderDescription description = provider.Describe();

        Assert.True(description.Available);
        Assert.Equal(0, probe.Calls);
    }

    [Theory]
    [InlineData("7.5", "7.5")]
    [InlineData("8.0\n", "8.0")]
    [InlineData("8.6\n8.9", "8.6")]
    public void Parse_reads_the_first_line_as_the_capability(string output, string expected)
    {
        ComputeCapabilityProbeResult result = NvidiaSmiComputeCapabilityProbe.Parse(output);

        Assert.Equal(ComputeCapabilityProbeStatus.Reported, result.Status);
        Assert.Equal(new Version(expected), result.Capability);
        Assert.Equal("", result.Evidence);
    }

    [Fact]
    public void Parse_reports_no_value_for_empty_output()
    {
        ComputeCapabilityProbeResult result = NvidiaSmiComputeCapabilityProbe.Parse("");

        Assert.Equal(ComputeCapabilityProbeStatus.NoValue, result.Status);
        Assert.Null(result.Capability);
        Assert.Equal("", result.Evidence);
    }

    [Theory]
    [InlineData("N/A", "N/A")]
    [InlineData("8", "8")]
    public void Parse_keeps_an_unreadable_line_as_evidence(string output, string evidence)
    {
        ComputeCapabilityProbeResult result = NvidiaSmiComputeCapabilityProbe.Parse(output);

        Assert.Equal(ComputeCapabilityProbeStatus.Malformed, result.Status);
        Assert.Null(result.Capability);
        Assert.Equal(evidence, result.Evidence);
    }

    private static PhononProvider CudaProvider(ScriptedCapabilityProbe probe)
    {
        string root = PhononProviderTests.CudaRuntime();
        return new PhononProvider(CudaOptions(root), probe);
    }

    private static PhononProviderOptions CudaOptions(string root) => PhononProviderTests.Options(root) with
    {
        Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root),
    };

    private static ScriptedCapabilityProbe Reported(Version capability) => new(new ComputeCapabilityProbeResult(
        ComputeCapabilityProbeStatus.Reported, capability, ""));

    private static string Destination() =>
        Path.Combine(WorkPaths.NewCaseDirectory("phonon-capability-destination"), "chunk.wav");
}

/// <summary>A probe the tests answer for, so no test depends on the machine's real GPU.</summary>
internal sealed class ScriptedCapabilityProbe(ComputeCapabilityProbeResult result) : IComputeCapabilityProbe
{
    public int Calls { get; private set; }

    public ComputeCapabilityProbeResult Probe(TimeSpan deadline)
    {
        Calls++;
        return result;
    }
}
