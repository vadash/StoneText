using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis;

/// <summary>
/// Application-relative worker bundle locations: the embeddable interpreter, the worker code, and
/// the pinned model tree, all resolved from the executable's directory. A missing asset is a
/// visible named failure before any process starts; nothing downloads.
/// </summary>
public sealed record WorkerAssetPaths(
    string PythonExecutable,
    string PythonPathFile,
    string WorkerScript,
    string CheckpointDirectory,
    IReadOnlyList<string> Checkpoints,
    string HuggingFaceCache,
    string SpacyModel);

public static class WorkerAssets
{
    public const string ProtocolVersion = "1";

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
            PythonExecutable: Path.Combine(runtime, "python.exe"),
            PythonPathFile: Path.Combine(runtime, "python312._pth"),
            WorkerScript: Path.Combine(appDirectory, "workers", "booknlp", "worker.py"),
            CheckpointDirectory: checkpointDirectory,
            Checkpoints: CheckpointNames.Select(name => Path.Combine(checkpointDirectory, name)).ToArray(),
            HuggingFaceCache: Path.Combine(appDirectory, "models", "huggingface"),
            SpacyModel: Path.Combine(appDirectory, "models", "spacy", "en_core_web_sm"));
    }

    /// <summary>Fails naming every missing asset; called before any process starts.</summary>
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
    }

    /// <summary>Builds the analysis job for one conversion: caller-owned files in its work area.</summary>
    public static AnalysisJob CreateJob(ImportResult import, IReadOnlyList<Chapter> includedChapters)
    {
        string analysisArea = Path.Combine(import.WorkRoot, "analysis");
        string input = Path.Combine(analysisArea, "input.json");
        WriteInput(input, import.ConversionId, includedChapters);
        return new AnalysisJob(
            import.ConversionId,
            import.WorkRoot,
            InputFile: input,
            OutputDirectory: Path.Combine(analysisArea, "output"),
            ResultFile: Path.Combine(analysisArea, "result.json"),
            ChildEnvironment: import.ChildEnvironment);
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
    string WorkRoot,
    string InputFile,
    string OutputDirectory,
    string ResultFile,
    IReadOnlyDictionary<string, string> ChildEnvironment);
