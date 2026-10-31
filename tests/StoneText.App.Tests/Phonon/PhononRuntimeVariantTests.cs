using System.Text.Json;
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
    public void The_cuda_variant_uses_the_sibling_folder_and_the_float_weights()
    {
        string root = WorkPaths.NewCaseDirectory("phonon-variant-cuda");
        string cuda = Path.Combine(Path.GetDirectoryName(root)!, "phonon-cuda");

        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root);

        Assert.Equal(PhononDevice.Cuda, variant.Kind);
        Assert.Equal("cuda", variant.Device);
        Assert.Equal(cuda, variant.RuntimeDirectory);
        Assert.Equal("ptts.exe", variant.ExecutableName);
        Assert.Equal("model", variant.ModelDirectory);
        Assert.Equal("model.safetensors", variant.WeightsFile);
        Assert.Null(variant.Quantization);
        Assert.Equal(Path.Combine(cuda, "ptts.exe"), variant.ExecutablePath);
        Assert.Equal(Path.Combine(cuda, "model", "model.safetensors"), variant.WeightsPath);
    }

    [Fact]
    public void The_cpu_variant_needs_no_runtime_libraries()
    {
        string root = WorkPaths.NewCaseDirectory("phonon-variant-cpu-libraries");

        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, root);

        Assert.Empty(variant.RequiredLibraries);
    }

    [Fact]
    public void The_cuda_variant_needs_the_runtime_libraries_the_pinned_component_stages()
    {
        // The pin owns the list, so a toolkit bump that changes it fails here instead of leaving
        // the provider reporting available with a library the release no longer stages.
        string manifestPath = Path.Combine(WorkPaths.RepoRoot, "build", "phonon-manifest.json");
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement cuda = manifest.RootElement.GetProperty("components").EnumerateArray()
            .Single(component => component.GetProperty("id").GetString() == "cuda");
        string[] expected = [.. cuda.GetProperty("libraries").EnumerateArray()
            .Select(library => library.GetProperty("name").GetString()!)];

        PhononRuntimeVariant variant = PhononRuntimeVariant.ForDevice(
            PhononDevice.Cuda, WorkPaths.NewCaseDirectory("phonon-variant-cuda-libraries"));

        Assert.Equal(expected, variant.RequiredLibraries);
    }

    [Fact]
    public void The_cuda_runtime_is_the_sibling_of_the_phonon_root()
    {
        Assert.Equal(
            @"C:\runtime\phonon-cuda",
            PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, @"C:\runtime\phonon").RuntimeDirectory);
        Assert.Equal(
            @"C:\runtime\phonon-cuda",
            PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, @"C:\runtime\phonon\").RuntimeDirectory);

        // A root with no parent segment has no folder to sit beside, so it falls back to a relative
        // sibling rather than throwing.
        string relative = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, "phonon").RuntimeDirectory;
        Assert.Equal(
            Path.GetFullPath("phonon-cuda"), Path.GetFullPath(relative));
    }

    [Fact]
    public void Two_device_modes_over_the_same_phonon_root_have_different_revisions()
    {
        string root = Path.Combine(WorkPaths.NewCaseDirectory("phonon-variant-modes"), "runtime", "phonon");
        string cudaRoot = Path.Combine(Path.GetDirectoryName(root)!, "phonon-cuda");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "ptts.exe"), [0x4D, 0x5A]);
        Directory.CreateDirectory(cudaRoot);
        File.WriteAllBytes(Path.Combine(cudaRoot, "ptts.exe"), [0x4D, 0x5A]);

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
