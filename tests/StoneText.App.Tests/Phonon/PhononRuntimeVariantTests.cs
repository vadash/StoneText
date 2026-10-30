using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The one runtime variant a conversion runs on. The variant is the only place a device is paired
/// with the weights and quantization ptts expects for it, so a caller cannot mix a CUDA device with
/// quantized weights. Its revision is the identity the conversion records, which is why a moved
/// install keeps it and two device modes do not.
/// </summary>
public sealed class PhononRuntimeVariantTests
{
    [Fact]
    public void The_cpu_variant_uses_the_root_runtime_and_the_quantized_weights()
    {
        string root = WorkPaths.NewCaseDirectory("phonon-variant-cpu");

        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, root);

        Assert.Equal(PhononDevice.Cpu, variant.Kind);
        Assert.Equal("cpu", variant.Device);
        Assert.Equal(root, variant.RuntimeDirectory);
        Assert.Equal("ptts.exe", variant.ExecutableName);
        Assert.Equal("model", variant.ModelDirectory);
        Assert.Equal("model.q8.gguf", variant.WeightsFile);
        Assert.Equal("q8_0", variant.Quantization);
        Assert.Equal(Path.Combine(root, "ptts.exe"), variant.ExecutablePath);
        Assert.Equal(Path.Combine(root, "model"), variant.ModelPath);
        Assert.Equal(Path.Combine(root, "model", "model.q8.gguf"), variant.WeightsPath);
    }

    [Fact]
    public void The_cuda_variant_uses_the_cuda_folder_and_unquantized_weights()
    {
        string root = WorkPaths.NewCaseDirectory("phonon-variant-cuda");

        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root);

        Assert.Equal(PhononDevice.Cuda, variant.Kind);
        Assert.Equal("cuda", variant.Device);
        Assert.Equal(Path.Combine(root, "cuda"), variant.RuntimeDirectory);
        Assert.Equal("ptts.exe", variant.ExecutableName);
        Assert.Equal("model", variant.ModelDirectory);
        Assert.Equal("model.f32.gguf", variant.WeightsFile);
        Assert.Null(variant.Quantization);
        Assert.Equal(Path.Combine(root, "cuda", "ptts.exe"), variant.ExecutablePath);
        Assert.Equal(Path.Combine(root, "cuda", "model", "model.f32.gguf"), variant.WeightsPath);
    }

    [Fact]
    public void Two_device_modes_over_the_same_runtime_have_different_revisions()
    {
        string root = WorkPaths.NewCaseDirectory("phonon-variant-modes");
        File.WriteAllBytes(Path.Combine(root, "ptts.exe"), [0x4D, 0x5A]);
        Directory.CreateDirectory(Path.Combine(root, "cuda"));
        File.WriteAllBytes(Path.Combine(root, "cuda", "ptts.exe"), [0x4D, 0x5A]);

        string cpu = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, root).Revision;
        string cuda = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root).Revision;

        Assert.StartsWith("sha256:", cpu, StringComparison.Ordinal);
        Assert.StartsWith("sha256:", cuda, StringComparison.Ordinal);
        Assert.NotEqual(cpu, cuda);
    }

    [Fact]
    public void A_variant_without_its_executable_is_unpublished()
    {
        string root = WorkPaths.NewCaseDirectory("phonon-variant-unpublished");

        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, root);

        Assert.Equal("unpublished", variant.Revision);
    }

    [Fact]
    public void A_variant_with_its_executable_hashes_its_runtime_facts()
    {
        string root = WorkPaths.NewCaseDirectory("phonon-variant-published");
        File.WriteAllBytes(Path.Combine(root, "ptts.exe"), [0x4D, 0x5A]);

        string revision = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, root).Revision;

        Assert.StartsWith("sha256:", revision, StringComparison.Ordinal);
    }

    [Fact]
    public void Moving_the_runtime_to_another_folder_keeps_the_revision()
    {
        string first = WorkPaths.NewCaseDirectory("phonon-variant-moved-a");
        string second = WorkPaths.NewCaseDirectory("phonon-variant-moved-b");
        File.WriteAllBytes(Path.Combine(first, "ptts.exe"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(second, "ptts.exe"), [0x4D, 0x5A]);

        string firstRevision = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, first).Revision;
        string secondRevision = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, second).Revision;

        Assert.Equal(firstRevision, secondRevision);
    }
}
