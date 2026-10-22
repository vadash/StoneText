using System.Security.Cryptography;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The runtime bundle gate: every manifest pin must hold at its exact production path — right
/// content at the right place — before any worker starts. Missing, corrupt, misplaced, or
/// ambient-site-enabling assets are named failures; nothing downloads.
/// </summary>
public sealed class WorkerAssetManifestTests
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private sealed record Pin(string Path, long Bytes, string Sha256, string What);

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
            pins.Add(new Pin(relativePath, content.Length, Convert.ToHexStringLower(SHA256.HashData(content)), $"fixture {relativePath}"));
        }
        File.WriteAllBytes(Path.Combine(runtime, "python312._pth"), "python312.zip\n.\npackages\n../../workers/booknlp"u8.ToArray());
        WriteManifest(appDirectory, pins);
        return (appDirectory, pins);
    }

    private static void WriteManifest(string appDirectory, IReadOnlyList<Pin> pins)
    {
        var document = new { pins = pins.Select(pin => new { path = pin.Path, bytes = pin.Bytes, sha256 = pin.Sha256, what = pin.What }) };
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
    public void Corrupt_pinned_asset_fails_at_its_exact_production_path()
    {
        (string appDirectory, _) = NewBundle("corrupt");
        string checkpoint = Path.Combine(appDirectory, "models", "booknlp", "big", "entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model");
        File.WriteAllBytes(checkpoint, [9, 9, 9, 9]);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetCorrupt, failure.Kind);
        Assert.Contains("entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model", failure.Message, StringComparison.Ordinal);
        Assert.Contains("sha256", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Right_content_somewhere_else_never_satisfies_a_pin()
    {
        (string appDirectory, _) = NewBundle("misplaced");
        // The pinned path receives a different file, while the pinned content legitimately
        // exists somewhere else in the tree: the pin must still fail.
        string pinned = Path.Combine(appDirectory, "models", "booknlp", "big", "entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model");
        string elsewhere = Path.Combine(appDirectory, "models", "huggingface", "identity-copy.model");
        File.WriteAllBytes(elsewhere, [5, 5, 5, 5]);
        // Same length as the pin, different content: the gate must reach the hash comparison,
        // not stop at the cheaper bytes check, for the wrong-file-at-right-name message to fire.
        File.WriteAllBytes(pinned, [1, 2, 3, 4]);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(
            () => WorkerAssets.Validate(WorkerAssets.Resolve(appDirectory)));

        Assert.Equal(AnalysisFailureKind.AssetCorrupt, failure.Kind);
        Assert.Contains("entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model", failure.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(elsewhere), "the elsewhere copy is not the pin; it must not satisfy it");
        Assert.Contains("wrong file at the right name", failure.Message, StringComparison.Ordinal);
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
        (string appDirectory, List<Pin> pins) = NewBundle("escape");
        WriteManifest(appDirectory, [new Pin("../../outside.bin", 1, "00", "escaping pin")]);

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
