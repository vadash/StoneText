using System.Security.Cryptography;
using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Analysis;

/// <summary>
/// Application-relative worker bundle locations: the embeddable interpreter, the worker code, and
/// the pinned model tree, all resolved from the executable's directory. A missing asset is a
/// visible named failure before any process starts; nothing downloads.
/// </summary>
public sealed record WorkerAssetPaths(
    string AppDirectory,
    string PythonExecutable,
    string PythonPathFile,
    string WorkerScript,
    string CheckpointDirectory,
    IReadOnlyList<string> Checkpoints,
    string HuggingFaceCache,
    string SpacyModel);

/// <summary>One manifest pin: an exact production-relative path with its identity.</summary>
public sealed record WorkerManifestPin(string Path, long Bytes, string Sha256, string What);

internal sealed record WorkerManifestDocument(IReadOnlyList<WorkerManifestPin> Pins);

public static class WorkerAssets
{
    public const string ProtocolVersion = "1";

    public const string ManifestFileName = "worker-manifest.json";

    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static readonly string[] CheckpointNames =
    [
        "entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model",
        "coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model",
        "speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model",
    ];

    public static WorkerAssetPaths Resolve(string appDirectory)
    {
        string runtime = Path.Combine(appDirectory, "runtime", "booknlp");
        string checkpointDirectory = Path.Combine(appDirectory, "models", "booknlp", "big");
        return new WorkerAssetPaths(
            AppDirectory: appDirectory,
            PythonExecutable: Path.Combine(runtime, "python.exe"),
            PythonPathFile: Path.Combine(runtime, "python312._pth"),
            WorkerScript: Path.Combine(appDirectory, "workers", "booknlp", "worker.py"),
            CheckpointDirectory: checkpointDirectory,
            Checkpoints: CheckpointNames.Select(name => Path.Combine(checkpointDirectory, name)).ToArray(),
            HuggingFaceCache: Path.Combine(appDirectory, "models", "huggingface"),
            SpacyModel: Path.Combine(appDirectory, "models", "spacy", "en_core_web_sm"));
    }

    /// <summary>
    /// The worker bundle's runtime identity: "sha256:&lt;hex&gt;" over the manifest when it sits in
    /// <paramref name="appDirectory"/>, otherwise "unpublished". A swapped bundle changes this
    /// value, and a build that stages no manifest reports that it published no revision.
    /// </summary>
    public static string RuntimeRevision(string appDirectory)
    {
        ArgumentNullException.ThrowIfNull(appDirectory);
        string manifest = Path.Combine(appDirectory, ManifestFileName);
        return File.Exists(manifest)
            ? "sha256:" + AtomicFile.Sha256HexOfFile(manifest)
            : "unpublished";
    }

    /// <summary>
    /// Fails naming every missing asset and verifying every manifest pin at its exact
    /// production path; called before any process starts. A wrong file at the pinned name is a
    /// failure even if the pinned content exists somewhere else in the tree.
    /// </summary>
    public static void Validate(WorkerAssetPaths assets)
    {
        var missing = new List<string>();
        void RequireFile(string path)
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                missing.Add(path);
        }
        void RequireDirectory(string path)
        {
            if (!Directory.Exists(path))
                missing.Add(path);
        }

        RequireFile(assets.PythonExecutable);
        RequireFile(assets.PythonPathFile);
        RequireFile(assets.WorkerScript);
        RequireDirectory(assets.CheckpointDirectory);
        foreach (string checkpoint in assets.Checkpoints)
            RequireFile(checkpoint);
        RequireDirectory(assets.HuggingFaceCache);
        RequireDirectory(assets.SpacyModel);
        // The pipeline is loaded by explicit path: config.cfg must sit at the model root.
        RequireFile(Path.Combine(assets.SpacyModel, "config.cfg"));

        if (missing.Count > 0)
        {
            throw new AnalysisFailedException(
                "Missing worker bundle assets; nothing was downloaded. Install the application bundle completely. Missing: "
                + string.Join("; ", missing),
                AnalysisFailureKind.AssetMissing);
        }

        VerifyRuntimeIsolation(assets);
        VerifyPinnedAssets(assets);
    }

    /// <summary>The shipped ._pth must never re-enable ambient site resolution.</summary>
    private static void VerifyRuntimeIsolation(WorkerAssetPaths assets)
    {
        string pathFile = File.ReadAllText(assets.PythonPathFile);
        if (pathFile.Contains("import site", StringComparison.Ordinal))
        {
            throw new AnalysisFailedException(
                $"The worker runtime {assets.PythonPathFile} re-enables ambient site resolution "
                + "('import site'); the bundle would import machine state instead of its own pinned packages.",
                AnalysisFailureKind.AssetCorrupt);
        }
    }

    /// <summary>
    /// Every manifest pin must match at its exact production path: right content, right place.
    /// A file whose hash exists elsewhere in the bundle does not satisfy a pin.
    /// </summary>
    private static void VerifyPinnedAssets(WorkerAssetPaths assets)
    {
        string manifestPath = Path.Combine(assets.AppDirectory, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new AnalysisFailedException(
                $"Missing worker bundle assets; nothing was downloaded. The worker bundle manifest is missing: {manifestPath}. "
                + "Install the application bundle completely.",
                AnalysisFailureKind.AssetMissing);
        }

        WorkerManifestDocument? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<WorkerManifestDocument>(File.ReadAllText(manifestPath), ManifestOptions);
        }
        catch (JsonException error)
        {
            throw new AnalysisFailedException(
                $"The worker bundle manifest is unreadable: {manifestPath} ({error.Message}).",
                AnalysisFailureKind.AssetCorrupt);
        }
        if (manifest?.Pins is not { Count: > 0 })
        {
            throw new AnalysisFailedException(
                $"The worker bundle manifest pins no production assets: {manifestPath}.",
                AnalysisFailureKind.AssetCorrupt);
        }

        string appRoot = Path.GetFullPath(assets.AppDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        foreach (WorkerManifestPin pin in manifest.Pins)
        {
            string fullPath = Path.GetFullPath(Path.Combine(assets.AppDirectory, pin.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(appRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new AnalysisFailedException(
                    $"Worker bundle manifest pin for '{pin.What}' escapes the application folder: {pin.Path}.",
                    AnalysisFailureKind.AssetCorrupt);
            }
            if (!File.Exists(fullPath))
            {
                throw new AnalysisFailedException(
                    $"Missing pinned worker asset '{pin.What}' at its production path {pin.Path}; nothing was downloaded. "
                    + "Install the application bundle completely.",
                    AnalysisFailureKind.AssetMissing);
            }
            var info = new FileInfo(fullPath);
            if (info.Length != pin.Bytes)
            {
                throw new AnalysisFailedException(
                    $"Pinned worker asset '{pin.What}' at {pin.Path} is {info.Length} bytes; the manifest pins {pin.Bytes}. "
                    + "The bundle is corrupt and nothing was downloaded.",
                    AnalysisFailureKind.AssetCorrupt);
            }
            using (FileStream stream = File.OpenRead(fullPath))
            {
                string actualHash = Convert.ToHexStringLower(SHA256.HashData(stream));
                if (!string.Equals(actualHash, pin.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AnalysisFailedException(
                        $"Pinned worker asset '{pin.What}' at {pin.Path} has sha256 {actualHash}; the manifest pins {pin.Sha256}. "
                        + "A wrong file at the right name is a corrupt bundle, and nothing was downloaded.",
                        AnalysisFailureKind.AssetCorrupt);
                }
            }
        }
    }

    /// <summary>Builds the analysis job for one conversion: caller-owned files in its work area.</summary>
    public static AnalysisJob CreateJob(ImportResult import, IReadOnlyList<Chapter> includedChapters)
    {
        AnalysisFiles paths = import.Tree.Analysis;
        WriteInput(paths.InputFile, import.ConversionId, includedChapters);
        return new AnalysisJob(
            import.ConversionId,
            InputFile: paths.InputFile,
            OutputDirectory: paths.OutputDirectory,
            ResultFile: paths.ResultFile,
            ChildEnvironment: import.Tree.ChildEnvironment);
    }

    private static void WriteInput(string path, string conversionId, IReadOnlyList<Chapter> chapters)
    {
        var payload = new
        {
            protocol_version = 1,
            conversion_id = conversionId,
            chapters = chapters.Select(chapter => new
            {
                spine_index = chapter.SpineIndex,
                source_href = chapter.SourceHref,
                text = chapter.Text,
            }),
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(payload));
    }
}

/// <summary>One analysis run over one conversion's owned files.</summary>
public sealed record AnalysisJob(
    string ConversionId,
    string InputFile,
    string OutputDirectory,
    string ResultFile,
    IReadOnlyDictionary<string, string> ChildEnvironment);
