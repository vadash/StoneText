using System.Text;
using StoneText.App.Conversion;
using StoneText.App.Persistence;

namespace StoneText.App.Phonon;

/// <summary>
/// The one staged Phonon runtime a conversion runs on: the device ptts is told to use, the
/// weights and quantization that device needs, and the runtime libraries it loads first.
/// Construction goes through <see cref="ForDevice"/>, so a caller can never pair a device with
/// another device's weights or quantization.
/// </summary>
internal sealed record PhononRuntimeVariant
{
    /// <summary>The CUDA runtime's folder name beside the phonon root.</summary>
    private const string CudaDirectoryName = "phonon-cuda";

    /// <summary>The ptts executable name, pinned by the bundle manifest.</summary>
    private const string ExecutableFileName = "ptts.exe";

    /// <summary>The checkpoint folder name inside the runtime, pinned by the bundle manifest.</summary>
    private const string ModelFolderName = "model";

    /// <summary>
    /// The CUDA runtime libraries the pinned component stages, matching the manifest's
    /// <c>libraries</c> list. ptts loads them before it can load any weights, so a chunk fails
    /// before the checkpoint check when one is absent.
    /// </summary>
    private static readonly string[] CudaRuntimeLibraries =
    [
        "cublas64_12.dll",
        "cublasLt64_12.dll",
        "cudart64_12.dll",
        "curand64_10.dll",
        "nvrtc-builtins64_129.dll",
        "nvrtc64_120_0.alt.dll",
        "nvrtc64_120_0.dll",
    ];

    /// <summary>The CPU runtime is self-contained, so it needs no library beside its executable.</summary>
    private static readonly string[] NoRuntimeLibraries = [];

    private PhononRuntimeVariant(
        PhononDevice kind, string device, string runtimeDirectory, string weightsFile, string? quantization)
    {
        Kind = kind;
        Device = device;
        RuntimeDirectory = runtimeDirectory;
        WeightsFile = weightsFile;
        Quantization = quantization;
    }

    /// <summary>The configured device mode that matches <see cref="Device"/>.</summary>
    public PhononDevice Kind { get; }

    /// <summary>The value ptts takes for <c>--device</c>.</summary>
    public string Device { get; }

    /// <summary>The staged runtime folder, which is also the child's working directory.</summary>
    public string RuntimeDirectory { get; }

    /// <summary>The ptts executable name, pinned by the bundle manifest.</summary>
    public string ExecutableName { get; } = ExecutableFileName;

    /// <summary>The checkpoint folder name inside the runtime, pinned by the bundle manifest.</summary>
    public string ModelDirectory { get; } = ModelFolderName;

    /// <summary>The checkpoint file name this device mode loads, pinned by the bundle manifest.</summary>
    public string WeightsFile { get; }

    /// <summary>
    /// The lowest compute capability the pinned CUDA kernels are compiled for
    /// (<c>__CUDA_ARCH__ &gt;= 800</c>). This is provider knowledge, not pin data: the bundle
    /// manifest does not carry it, because a rebuilt runtime does not change the floor ptts needs.
    /// </summary>
    public static readonly Version MinimumCudaComputeCapability = new(8, 0);

    /// <summary>
    /// The runtime libraries the device needs beside its executable: the CUDA runtime's pinned
    /// set, and none for the CPU runtime. A property rather than constructor state, so the record's
    /// equality stays over the facts the device is paired with.
    /// </summary>
    public IReadOnlyList<string> RequiredLibraries =>
        Kind == PhononDevice.Cuda ? CudaRuntimeLibraries : NoRuntimeLibraries;

    /// <summary>
    /// The value ptts takes for <c>--quant</c>, or null when the weights are not quantized. ptts
    /// documents <c>--quant</c> for the CPU backend only, so the CUDA variant leaves it out.
    /// </summary>
    public string? Quantization { get; }

    /// <summary>The executable path the child launcher starts.</summary>
    public string ExecutablePath => Path.Combine(RuntimeDirectory, ExecutableName);

    /// <summary>The checkpoint folder the <c>-m</c> flag names.</summary>
    public string ModelPath => Path.Combine(RuntimeDirectory, ModelDirectory);

    /// <summary>The checkpoint file the <c>--weights</c> flag names.</summary>
    public string WeightsPath => Path.Combine(ModelPath, WeightsFile);

    /// <summary>
    /// The runtime identity a conversion records: a hash over the device, executable name, weights
    /// file, and quantization when the executable exists, and "unpublished" otherwise. The staged
    /// folder is deliberately absent from the hash, so moving the install keeps the identity, while
    /// two device modes or two weight sets hash differently.
    /// </summary>
    public string Revision
    {
        get
        {
            if (!File.Exists(ExecutablePath))
                return SynthesisIdentity.UnpublishedRevision;
            string facts = string.Join(
                '\n', "phonon-runtime-v1", Device, ExecutableName, WeightsFile, Quantization ?? "");
            return "sha256:" + AtomicFile.Sha256Hex(Encoding.UTF8.GetBytes(facts));
        }
    }

    /// <summary>
    /// The variant for one configured device mode. The CPU runtime lives at the phonon root with
    /// quantized weights; the CUDA runtime lives in the <c>phonon-cuda</c> folder beside that root
    /// with unquantized weights, because the two runtimes are staged side by side. Every other mode
    /// is rejected, because the config validator already refuses it.
    /// </summary>
    public static PhononRuntimeVariant ForDevice(PhononDevice device, string phononDirectory)
    {
        ArgumentNullException.ThrowIfNull(phononDirectory);
        return device switch
        {
            PhononDevice.Cpu => new PhononRuntimeVariant(
                device, "cpu", phononDirectory, "model.q8.gguf", "q8_0"),
            PhononDevice.Cuda => new PhononRuntimeVariant(
                device, "cuda", CudaDirectoryOf(phononDirectory), "model.safetensors", quantization: null),
            _ => throw new ArgumentOutOfRangeException(
                nameof(device), device, "The configuration validator rejects any other Phonon device."),
        };
    }

    /// <summary>
    /// The CUDA folder beside the phonon root. A root with no parent segment has no folder to sit
    /// beside, so it gets the relative path <c>&lt;root&gt;/../phonon-cuda</c> instead of an
    /// exception.
    /// </summary>
    private static string CudaDirectoryOf(string phononDirectory)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(phononDirectory);
        string? parent = Path.GetDirectoryName(trimmed);
        return string.IsNullOrEmpty(parent)
            ? Path.Combine(trimmed, "..", CudaDirectoryName)
            : Path.Combine(parent, CudaDirectoryName);
    }
}
