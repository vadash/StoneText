using System.Globalization;
using System.Text.Json;
using StoneText.App.OmniVoice;
using StoneText.App.Phonon;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Tests.Phonon;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The staged OmniVoice runtime the provider tests drive: the pinned embeddable interpreter, the
/// fixture worker script, the real pinned catalog, a complete model snapshot, and one scripted
/// CUDA answer. A worker that fails once for a text marker uses the fixture log to prove which
/// process served which chunk. A delay holds every request the worker logs, so two chunks sent
/// together overlap instead of queueing behind each other.
/// </summary>
internal sealed class OmniVoiceFixture
{
    public const string ModelRevision = "c5fdb5ccb189668d56333f77ba2629f4cd7535f4";
    public const string RuntimeRevision = "sha256:fixture-omnivoice-runtime";
    public const string FailMarkerVariable = "OMNIVOICE_FIXTURE_FAIL_MARKER";
    public const string LogVariable = "OMNIVOICE_FIXTURE_LOG";
    public const string DelayVariable = "OMNIVOICE_FIXTURE_DELAY_MS";
    public const string Elowen = "stone-elowen";

    private OmniVoiceFixture(
        string root,
        string pythonExecutable,
        string workerScript,
        string catalogPath,
        string modelHome,
        string logPath,
        string tempDirectory,
        string? failMarker,
        int delayMs)
    {
        Root = root;
        PythonExecutable = pythonExecutable;
        WorkerScript = workerScript;
        CatalogPath = catalogPath;
        ModelHome = modelHome;
        LogPath = logPath;
        TempDirectory = tempDirectory;
        FailMarker = failMarker;
        DelayMs = delayMs;
    }

    public string Root { get; }

    public string PythonExecutable { get; }

    public string WorkerScript { get; }

    public string CatalogPath { get; }

    public string ModelHome { get; }

    public string LogPath { get; }

    public string TempDirectory { get; }

    public string? FailMarker { get; }

    /// <summary>How long the fixture worker holds each request before it answers.</summary>
    public int DelayMs { get; }

    public string SnapshotDirectory =>
        Path.Combine(ModelHome, "hub", "models--k2-fsa--OmniVoice", "snapshots", ModelRevision);

    public static OmniVoiceFixture Stage(
        string caseName,
        string? failMarker = null,
        bool stageModel = true,
        int delayMs = 0)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string root = WorkPaths.NewCaseDirectory(caseName);
        string catalog = Path.Combine(root, "catalog.jsonl");
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "omnivoice", "catalog.jsonl"), catalog);
        string modelHome = Path.Combine(root, "models", "huggingface");
        string snapshot = Path.Combine(modelHome, "hub", "models--k2-fsa--OmniVoice", "snapshots", ModelRevision);
        Directory.CreateDirectory(snapshot);
        if (stageModel)
        {
            File.WriteAllBytes(Path.Combine(snapshot, "config.json"), [0x7B, 0x7D]);
            File.WriteAllBytes(Path.Combine(snapshot, "model.safetensors"), [0x01]);
        }
        string temp = Path.Combine(root, "tmp");
        Directory.CreateDirectory(temp);
        return new OmniVoiceFixture(
            root,
            python,
            Path.Combine(scripts, "omnivoice_fixture_worker.py"),
            catalog,
            modelHome,
            Path.Combine(root, "fixture-worker.log"),
            temp,
            failMarker,
            delayMs);
    }

    /// <summary>The provider options this fixture stages, with its own scripted CUDA answer.</summary>
    public OmniVoiceProviderOptions Options(ComputeCapabilityProbeResult? capability = null) => new()
    {
        PythonExecutable = PythonExecutable,
        WorkerScript = WorkerScript,
        WorkingDirectory = Root,
        ModelHome = ModelHome,
        ModelRevision = ModelRevision,
        RuntimeRevision = RuntimeRevision,
        CatalogPath = CatalogPath,
        ChildEnvironment = ChildEnvironment(),
        CapabilityProbe = new ScriptedCapabilityProbe(
            capability ?? new ComputeCapabilityProbeResult(
                ComputeCapabilityProbeStatus.Reported, new Version(7, 5), "")),
        HandshakeTimeout = TimeSpan.FromSeconds(20),
        TotalTimeout = TimeSpan.FromSeconds(45),
    };

    /// <summary>The fixture log as written, one entry per request, failure, or completion.</summary>
    public IReadOnlyList<OmniVoiceFixtureLogEntry> LogEntries()
    {
        if (!File.Exists(LogPath))
            return [];
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        };
        return [.. File.ReadAllLines(LogPath)
            .Where(line => line.Length > 0)
            .Select(line => JsonSerializer.Deserialize<OmniVoiceFixtureLogEntry>(line, options)!)];
    }

    public string Destination(string name) => Path.Combine(Root, "out", name + ".wav");

    private Dictionary<string, string> ChildEnvironment()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TEMP"] = TempDirectory,
            ["TMP"] = TempDirectory,
            [LogVariable] = LogPath,
        };
        if (FailMarker is not null)
            environment[FailMarkerVariable] = FailMarker;
        if (DelayMs > 0)
            environment[DelayVariable] = DelayMs.ToString(CultureInfo.InvariantCulture);
        return environment;
    }
}

/// <summary>One line the fixture worker appends: what it saw, which process served it, and the
/// environment the provider handed it.</summary>
internal sealed record OmniVoiceFixtureLogEntry(
    string Event,
    int Pid,
    string? Text,
    string? Instruct,
    string? RefAudio,
    string? RefText,
    string? HfHome,
    string? HfHubOffline,
    string? TransformersOffline,
    string? OmnivoiceRevision,
    string? Temp,
    string? Voice = null,
    string? AnchorPath = null,
    int? Seed = null,
    string? Language = null,
    bool? AnchorExisted = null);
