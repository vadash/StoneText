using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The runtime bundle gate: every manifest pin must exist at its exact production path before any
/// worker starts. Missing, misplaced, or ambient-site-enabling assets are named failures; pin
/// contents are not re-hashed at runtime and nothing downloads.
/// </summary>
public sealed class WorkerAssetManifestTests
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private sealed record Pin(string Path, string What);

    private static (string AppDirectory, List<Pin> Pins) NewBundle(string label)
    {
        string appDirectory = Path.Combine(WorkPaths.NewCaseDirectory($"assets-{label}"), "St one Tëxt Äpp");
        string runtime = Path.Combine(appDirectory, "runtime", "booknlp");
        Directory.CreateDirectory(runtime);
        Directory.CreateDirectory(Path.Combine(appDirectory, "workers", "booknlp"));
        string checkpointDirectory = Path.Combine(appDirectory, "models", "booknlp", "big");
        Directory.CreateDirectory(checkpointDirectory);
        Directory.CreateDirectory(Path.Combine(appDirectory, "models", "huggingface"));
        string spacyModel = Path.Combine(appDirectory, "models", "spacy", "en_core_web_sm");
        Directory.CreateDirectory(spacyModel);

        var files = new List<(string RelativePath, byte[] Content)>
        {
            ("runtime/booknlp/python.exe", [1, 2, 3]),
            ("workers/booknlp/worker.py", [4]),
            ("models/booknlp/big/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model", [5, 5, 5, 5]),
            ("models/booknlp/big/coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model", [6, 6, 6, 6]),
            ("models/booknlp/big/speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model", [7, 7, 7, 7]),
            ("models/spacy/en_core_web_sm/config.cfg", [8]),
        };
        var pins = new List<Pin>();
        foreach ((string relativePath, byte[] content) in files)
        {
            string full = Path.Combine(appDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, content);
            pins.Add(new Pin(relativePath, $"fixture {relativePath}"));
        }
        File.WriteAllBytes(Path.Combine(runtime, "python312._pth"), "python312.zip\n.\npackages\n../../workers/booknlp"u8.ToArray());
        WriteManifest(appDirectory, pins);
        return (appDirectory, pins);
    }

    private static void WriteManifest(string appDirectory, IReadOnlyList<Pin> pins)
    {
        var document = new { pins = pins.Select(pin => new { path = pin.Path, what = pin.What }) };
        File.WriteAllText(
            Path.Combine(appDirectory, "worker-manifest.json"),
            JsonSerializer.Serialize(document, ManifestOptions));
    }

    private static void WritePth(string appDirectory, string content) =>
        File.WriteAllBytes(
            Path.Combine(appDirectory, "runtime", "booknlp", "python312._pth"),
            System.Text.Encoding.ASCII.GetBytes(content));

    [Fact]
    public void Complete_bundle_with_exact_path_pins_validates()
    {
        (string appDirectory, _) = NewBundle("ok");
        WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory));
    }

    [Fact]
    public void Missing_manifest_is_a_named_missing_asset_failure()
    {
        (string appDirectory, _) = NewBundle("no-manifest");
        File.Delete(Path.Combine(appDirectory, "worker-manifest.json"));

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetMissing, failure.Kind);
        Assert.Contains("manifest is missing", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Pin_naming_a_file_the_bundle_never_staged_is_a_named_missing_failure()
    {
        (string appDirectory, List<Pin> pins) = NewBundle("unstaged-pin");
        WriteManifest(appDirectory, [.. pins, new Pin("models/huggingface/never-staged.bin", "never staged")]);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetMissing, failure.Kind);
        Assert.Contains("never staged", failure.Message, StringComparison.Ordinal);
        Assert.Contains("models/huggingface/never-staged.bin", failure.Message, StringComparison.Ordinal);
        Assert.Contains("nothing was downloaded", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_somewhere_else_never_satisfies_a_pin()
    {
        (string appDirectory, _) = NewBundle("misplaced");
        // The pinned path loses its file while an identical copy sits elsewhere in the tree: the
        // pin is an exact path, so the copy must not satisfy it.
        string pinned = Path.Combine(appDirectory, "models", "booknlp", "big", "entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model");
        string elsewhere = Path.Combine(appDirectory, "models", "huggingface", "identity-copy.model");
        File.Move(pinned, elsewhere);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetMissing, failure.Kind);
        Assert.Contains("entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model", failure.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(elsewhere), "the elsewhere copy is not the pin; it must not satisfy it");
    }

    [Fact]
    public void Ambient_site_path_file_is_a_named_corrupt_failure()
    {
        (string appDirectory, _) = NewBundle("site-enabled");
        WritePth(appDirectory, "python312.zip\n.\npackages\nimport site");

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetCorrupt, failure.Kind);
        Assert.Contains("ambient site", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Pin_escaping_the_application_folder_is_a_named_corrupt_failure()
    {
        (string appDirectory, _) = NewBundle("escape");
        WriteManifest(appDirectory, [new Pin("../../outside.bin", "escaping pin")]);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetCorrupt, failure.Kind);
        Assert.Contains("escapes the application folder", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_with_no_pins_is_a_named_corrupt_failure()
    {
        (string appDirectory, _) = NewBundle("no-pins");
        WriteManifest(appDirectory, []);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetCorrupt, failure.Kind);
        Assert.Contains("pins no production assets", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pinned_asset_absent_from_its_production_path_is_a_named_missing_failure()
    {
        (string appDirectory, _) = NewBundle("pin-absent");
        File.Delete(Path.Combine(
            appDirectory, "models", "booknlp", "big", "coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model"));

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetMissing, failure.Kind);
        Assert.Contains("coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model", failure.Message, StringComparison.Ordinal);
        Assert.Contains("nothing was downloaded", failure.Message, StringComparison.Ordinal);
    }
}
