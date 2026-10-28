using System.Text.Json;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Resolves the pinned Phonon runtime (ptts.exe, the quantized checkpoint, and the voice catalog)
/// for the real-synthesis tests. A PHONON_RUNTIME_DIR in the environment wins, so a gate that
/// exports one pins the copy under test; a direct `dotnet test` falls back to the verified cache
/// copy and then the published release. Each candidate is verified against the checked-in
/// manifest, and a missing runtime is a named failure rather than a skipped test, because the real
/// synthesis is the only evidence that ptts writes the audio the provider declares.
/// </summary>
internal static class PhononRuntimeFixture
{
    internal const string EnvironmentVariable = "PHONON_RUNTIME_DIR";

    private static readonly Lazy<string> Resolved = new(Resolve);

    /// <summary>The verified staged runtime folder that holds ptts.exe, model/, and voices.jsonl.</summary>
    public static string RuntimeDirectory => Resolved.Value;

    public static string ExecutablePath => Path.Combine(RuntimeDirectory, "ptts.exe");

    public static string CatalogPath => Path.Combine(RuntimeDirectory, "voices.jsonl");

    private static string Resolve()
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return VerifyAgainstPin(fromEnvironment);

        string cache = Path.Combine(WorkPaths.CacheRoot, "vendor", "phonon");
        if (File.Exists(Path.Combine(cache, "ptts.exe")))
            return VerifyAgainstPin(cache);

        string release = Path.Combine(
            WorkPaths.ScratchRoot, "release", "StoneText-win-x64", "runtime", "phonon");
        if (File.Exists(Path.Combine(release, "ptts.exe")))
            return VerifyAgainstPin(release);

        throw new InvalidOperationException(
            "The pinned Phonon runtime is not staged. Run build/Invoke-Checks.ps1 (it installs the "
            + "verified cache copy), or build/Invoke-Checks.ps1 -Mode Publish.");
    }

    /// <summary>
    /// A direct `dotnet test` may pick up any copy of the bundle, so the executable is checked
    /// against the checked-in manifest before a test is allowed to treat it as the pinned tool.
    /// </summary>
    private static string VerifyAgainstPin(string directory)
    {
        string executable = Path.Combine(directory, "ptts.exe");
        if (!File.Exists(executable))
        {
            throw new InvalidOperationException(
                $"The Phonon runtime at {directory} holds no ptts.exe; run build/Invoke-Checks.ps1 to stage it.");
        }

        string manifest = Path.Combine(WorkPaths.RepoRoot, "build", "phonon-manifest.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        foreach (JsonElement tool in document.RootElement.GetProperty("tools").EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString()!;
            string path = Path.Combine(directory, name);
            string expected = tool.GetProperty("sha256").GetString()!;
            long bytes = tool.GetProperty("bytes").GetInt64();
            using FileStream stream = File.OpenRead(path);
            string actual = Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(stream));
            if (actual != expected || new FileInfo(path).Length != bytes)
            {
                throw new InvalidOperationException(
                    $"The staged {name} at {path} is not the pinned tool; run build/Invoke-Checks.ps1 to reinstall it.");
            }
        }
        return directory;
    }
}
