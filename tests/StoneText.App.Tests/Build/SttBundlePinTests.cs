using System.Text.RegularExpressions;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Build;

/// <summary>
/// The release bundle carries the two models the STT worker loads offline. This pins the
/// records that make that true, without fetching anything: every snapshot the staging table
/// names has a matching download pin at the same commit, the gated pyannote pins ask for the
/// build-time token, and every requirement the STT runtime installs has a pinned artifact.
/// The expected model ids are the worker's engine contract, not values read back from it.
/// </summary>
public sealed partial class SttBundlePinTests
{
    private const string TurboAlias = "mobiuslabsgmbh/faster-whisper-large-v3-turbo";
    private const string DiarizationPipeline = "pyannote/speaker-diarization-3.1";
    private const string SegmentationModel = "pyannote/segmentation-3.0";
    private const string EmbeddingModel = "pyannote/wespeaker-voxceleb-resnet34-LM";

    private static readonly string[] TurboFiles =
    [
        "config.json", "model.bin", "preprocessor_config.json", "tokenizer.json", "vocabulary.json",
    ];

    [Fact]
    public void Every_staged_snapshot_pin_is_pinned_and_the_stt_models_are_the_worker_contract()
    {
        Dictionary<string, (string Url, bool Gated)> pins = ReadPins();
        List<Snapshot> snapshots = ReadSnapshots();

        // Every staged file comes from a pin.
        foreach (Snapshot snapshot in snapshots)
        {
            Assert.NotEmpty(snapshot.Files);
            foreach (string pinName in snapshot.Files.Values)
                Assert.True(pins.ContainsKey(pinName), $"staging names unknown pin '{pinName}'");
        }

        // faster-whisper 1.2.1 maps 'large-v3-turbo' to this repo id, so the offline cache folder
        // carries the alias even though the Hub repo has since been renamed.
        Snapshot turbo = Assert.Single(snapshots, s => s.Repo == TurboAlias);
        Assert.Equal(
            TurboFiles,
            turbo.Files.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("large-v3-turbo", ReadWorkerConstant("DEFAULT_MODEL"));

        // pyannote loads the pipeline config, which names both dependent snapshots by repo id.
        Snapshot diarization = Assert.Single(snapshots, s => s.Repo == DiarizationPipeline);
        Snapshot segmentation = Assert.Single(snapshots, s => s.Repo == SegmentationModel);
        Snapshot embedding = Assert.Single(snapshots, s => s.Repo == EmbeddingModel);
        Assert.True(diarization.Files.ContainsKey("config.yaml"));
        Assert.True(segmentation.Files.ContainsKey("pytorch_model.bin"));
        Assert.True(embedding.Files.ContainsKey("pytorch_model.bin"));
        Assert.Equal(DiarizationPipeline, ReadWorkerConstant("DIARIZATION_MODEL"));

        // The four STT snapshots are commit-pinned: an offline cache folder must name the exact
        // revision whose bytes were downloaded, never a moving branch.
        Snapshot[] committed = [turbo, diarization, segmentation, embedding];
        foreach (Snapshot snapshot in committed)
        {
            foreach (string pinName in snapshot.Files.Values)
                Assert.Contains($"/resolve/{snapshot.Commit}/", pins[pinName].Url);
        }

        // The gated repos need the user's build-time token; the public ones must not ask for it.
        foreach (string pinName in diarization.Files.Values.Concat(segmentation.Files.Values))
            Assert.True(pins[pinName].Gated, $"gated repo pin '{pinName}' must carry the Hugging Face token");
        foreach (string pinName in turbo.Files.Values.Concat(embedding.Files.Values))
            Assert.False(pins[pinName].Gated, $"public repo pin '{pinName}' must not send a token");
    }

    [Fact]
    public void Every_stt_requirement_has_a_pinned_artifact_and_the_engine_stack_is_present()
    {
        Dictionary<string, (string Url, bool Gated)> pins = ReadPins();
        HashSet<string> artifacts = [.. pins.Keys];
        string[] requirements = [.. File.ReadAllLines(Path.Combine(WorkPaths.RepoRoot, "build", "pip-stt-requirements.txt"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))];

        // Nothing may rely on an index: every requirement resolves from the pinned download cache.
        foreach (string requirement in requirements)
        {
            (string distribution, string version) = SplitRequirement(requirement);
            Assert.True(
                artifacts.Any(a => MatchesArtifact(a, distribution, version)),
                $"requirement '{requirement}' has no pinned artifact");
        }

        Assert.Contains(requirements, line => line.StartsWith("pyannote.audio==", StringComparison.Ordinal));
        Assert.Contains(requirements, line => line.StartsWith("docopt==", StringComparison.Ordinal));

        // torch and torchaudio are staged once in the shared CUDA runtime, which stt reaches
        // through ../shared-cu128/packages on its ._pth instead of duplicating the wheels.
        Assert.DoesNotContain(requirements, line =>
            line.StartsWith("torch==", StringComparison.Ordinal) ||
            line.StartsWith("torchaudio==", StringComparison.Ordinal));
        string runtimeSpecs = File.ReadAllText(Path.Combine(WorkPaths.RepoRoot, "build", "bundle", "WorkerRuntimes.ps1"));
        Match shared = SharedRuntimeSpec().Match(runtimeSpecs);
        Assert.True(shared.Success, "WorkerRuntimes.ps1 declares no shared-cu128 runtime spec");
        string sharedBody = shared.Groups["body"].Value;
        Match stt = SttRuntimeSpec().Match(runtimeSpecs);
        Assert.True(stt.Success, "WorkerRuntimes.ps1 declares no stt runtime spec");
        Assert.Contains("'../shared-cu128/packages'", stt.Groups["body"].Value, StringComparison.Ordinal);
        string[] sharedRequirements = [.. SharedTorchRequirement().Matches(sharedBody).Select(match => match.Groups["req"].Value)];
        foreach (string requirement in sharedRequirements)
        {
            (string distribution, string version) = SplitRequirement(requirement);
            Assert.True(
                artifacts.Any(a => MatchesArtifact(a, distribution, version)),
                $"shared requirement '{requirement}' has no pinned artifact");
        }
        Assert.Contains(sharedRequirements, line => line.StartsWith("torch==", StringComparison.Ordinal));
        Assert.Contains(sharedRequirements, line => line.StartsWith("torchaudio==", StringComparison.Ordinal));
    }

    private static Dictionary<string, (string Url, bool Gated)> ReadPins()
    {
        string text = File.ReadAllText(Path.Combine(WorkPaths.RepoRoot, "build", "bundle", "worker-install", "Pins.ps1"));
        Dictionary<string, (string Url, bool Gated)> pins = [];
        foreach (Match match in PinRecord().Matches(text))
            pins[match.Groups["pin"].Value] = (match.Groups["url"].Value, match.Groups["auth"].Success);
        Assert.NotEmpty(pins);
        return pins;
    }

    private static List<Snapshot> ReadSnapshots()
    {
        string text = File.ReadAllText(Path.Combine(WorkPaths.RepoRoot, "build", "bundle", "worker-install", "Stage.ps1"));
        List<Snapshot> snapshots = [];
        foreach (Match match in SnapshotRecord().Matches(text))
        {
            Dictionary<string, string> files = [];
            foreach (Match file in SnapshotFile().Matches(match.Groups["files"].Value))
                files[file.Groups["file"].Value] = file.Groups["pin"].Value;
            snapshots.Add(new Snapshot(match.Groups["repo"].Value, match.Groups["commit"].Value, files));
        }
        Assert.NotEmpty(snapshots);
        return snapshots;
    }

    private static string ReadWorkerConstant(string name)
    {
        string text = File.ReadAllText(Path.Combine(WorkPaths.RepoRoot, "workers", "stt", "worker.py"));
        Match match = Regex.Match(text, $"""^{name} = "(?<value>[^"]+)"$""", RegexOptions.Multiline);
        Assert.True(match.Success, $"workers/stt/worker.py declares no {name}");
        return match.Groups["value"].Value;
    }

    private static (string Distribution, string Version) SplitRequirement(string requirement)
    {
        int separator = requirement.IndexOf("==", StringComparison.Ordinal);
        Assert.True(separator > 0, $"unexpected requirement line '{requirement}'");
        return (Normalize(requirement[..separator]), requirement[(separator + 2)..]);
    }

    private static string Normalize(string distribution) =>
        string.Join('-', distribution.ToLowerInvariant().Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries));

    private static bool MatchesArtifact(string artifact, string distribution, string version)
    {
        string stem = artifact.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
            ? artifact[..^".tar.gz".Length]
            : artifact;
        Match match = ArtifactName().Match(stem);
        return match.Success
            && Normalize(match.Groups["dist"].Value) == distribution
            && string.Equals(match.Groups["ver"].Value, version, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record Snapshot(string Repo, string Commit, Dictionary<string, string> Files);

    [GeneratedRegex("""name = '(?<pin>[^']+)'; url = '(?<url>[^']+)'(?:; auth = '(?<auth>[^']+)')?""")]
    private static partial Regex PinRecord();

    [GeneratedRegex("""@\{ Repo = '(?<repo>[^']+)'; Commit = '(?<commit>[^']+)'; Files = \[ordered\]@\{(?<files>.*?)\}\s*\}""", RegexOptions.Singleline)]
    private static partial Regex SnapshotRecord();

    [GeneratedRegex("""'(?<file>[^']+)'\s*=\s*'(?<pin>[^']+)'""")]
    private static partial Regex SnapshotFile();

    [GeneratedRegex("""^(?<dist>.+?)-(?<ver>\d[^-]*)""")]
    private static partial Regex ArtifactName();

    [GeneratedRegex("""Name\s*=\s*'shared-cu128'(?<body>.*?)Name\s*=\s*'omnivoice'""", RegexOptions.Singleline)]
    private static partial Regex SharedRuntimeSpec();

    [GeneratedRegex("""'(?<req>(?:torch|torchaudio)==[^']+)'""")]
    private static partial Regex SharedTorchRequirement();

    [GeneratedRegex("""Name\s*=\s*'stt'(?<body>.*?)Manifest\s*=\s*@\{""", RegexOptions.Singleline)]
    private static partial Regex SttRuntimeSpec();
}
