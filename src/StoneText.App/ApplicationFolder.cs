using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.OmniVoice;

namespace StoneText.App;

/// <summary>
/// The application folder located once per run: every staged path and runtime fact the providers
/// and workers need, all answered from one root. Opening composes the paths and reads the worker
/// manifest for the runtime identity and the OmniVoice section; it reads no other file, validates
/// nothing, and never throws for an asset the bundle failed to stage. The FFmpeg pair and Calibre
/// converter stay use-time resolutions, so a missing tool fails the export or import that needed it.
/// </summary>
internal sealed record ApplicationFolder
{
    private ApplicationFolder(string root)
    {
        Root = root;
        BookNlp = WorkerAssets.Resolve(root);
        EdgePythonExecutable = Path.Combine(root, "runtime", "edge", "python.exe");
        EdgeWorkerScript = Path.Combine(root, "workers", "edge", "worker.py");
        PhononRoot = Path.Combine(root, "runtime", "phonon");
        OmniVoice = OmniVoiceRuntime.Read(root);
        OmniVoicePythonExecutable = Path.Combine(root, "runtime", "omnivoice", "python.exe");
        OmniVoiceWorkerScript = Path.Combine(root, "workers", "omnivoice", "worker.py");
        HuggingFaceModels = Path.Combine(root, "models", "huggingface");
        WorkerRevision = WorkerAssets.RuntimeRevision(root);
    }

    public static ApplicationFolder Open(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new ApplicationFolder(root);
    }

    public string Root { get; }

    /// <summary>The BookNLP bundle: interpreter, worker script, checkpoints, and pinned models.</summary>
    public WorkerAssetPaths BookNlp { get; }

    public string EdgePythonExecutable { get; }

    public string EdgeWorkerScript { get; }

    public string PhononRoot { get; }

    /// <summary>The OmniVoice runtime facts the worker manifest stages.</summary>
    public OmniVoiceRuntime OmniVoice { get; }

    public string OmniVoicePythonExecutable { get; }

    public string OmniVoiceWorkerScript { get; }

    public string HuggingFaceModels { get; }

    /// <summary>The worker bundle identity: the manifest hash, or "unpublished" when none ships.</summary>
    public string WorkerRevision { get; }

    /// <summary>Resolves the bundled pair on demand; a missing pair fails the export that needed it.</summary>
    public FfmpegTools ResolveFfmpeg() => FfmpegTools.Resolve(Root);

    /// <summary>Resolves the bundled converter on demand; a missing tree fails the import that needed it.</summary>
    public CalibreTools ResolveCalibre() => CalibreTools.Resolve(Root);
}
