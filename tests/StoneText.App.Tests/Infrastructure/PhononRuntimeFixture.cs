using System.Text.Json;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Resolves the pinned Phonon CPU component (its tools, the quantized checkpoint, and the voice
/// catalog) for the real-synthesis tests. A PHONON_RUNTIME_DIR in the environment wins, so a gate
/// that exports one pins the copy under test; a direct `dotnet test` falls back to the verified
/// cache copy and then the published release. Each candidate is verified against the checked-in
/// manifest's component pin, and a missing runtime is a named failure rather than a skipped test,
/// because the real synthesis is the only evidence that ptts writes the audio the provider
/// declares.
/// </summary>
internal static class PhononRuntimeFixture
{
    internal const string EnvironmentVariable = "PHONON_RUNTIME_DIR";

    private const string ComponentId = "cpu";

    private static readonly Lazy<StagedRuntime> Resolved = new(Resolve);

    /// <summary>The verified staged component folder that holds the pinned tools, model, and catalog.</summary>
    public static string RuntimeDirectory => Resolved.Value.Directory;

    public static string ExecutablePath => Path.Combine(RuntimeDirectory, Resolved.Value.Component.Tools[0].Name);

    public static string CatalogPath => Path.Combine(RuntimeDirectory, Resolved.Value.Component.CatalogName);

    private static StagedRuntime Resolve()
    {
        Component component = ReadComponent();
        string? fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return new StagedRuntime(VerifyAgainstPin(fromEnvironment, component), component);

        string cache = Path.Combine(WorkPaths.CacheRoot, "vendor", component.Id);
        if (File.Exists(Path.Combine(cache, component.Tools[0].Name)))
            return new StagedRuntime(VerifyAgainstPin(cache, component), component);

        string release = Path.Combine(
            WorkPaths.ScratchRoot, "release", "StoneText-win-x64", component.StagedPath);
        if (File.Exists(Path.Combine(release, component.Tools[0].Name)))
            return new StagedRuntime(VerifyAgainstPin(release, component), component);

        throw new InvalidOperationException(
            "The pinned Phonon runtime is not staged. Run build/Invoke-Checks.ps1 (it installs the "
            + "verified cache copy), or build/Invoke-Checks.ps1 -Mode Publish -Manual.");
    }

    /// <summary>
    /// Reads the component the real-synthesis tests pin. The pin is a list, so the CPU entry is
    /// selected by id; a pin that no longer records it is a named failure, not a silent fallback.
    /// </summary>
    private static Component ReadComponent()
    {
        string manifest = Path.Combine(WorkPaths.RepoRoot, "build", "phonon-manifest.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        foreach (JsonElement element in document.RootElement.GetProperty("components").EnumerateArray())
        {
            if (element.GetProperty("id").GetString() != ComponentId)
                continue;
            var tools = new List<Tool>();
            foreach (JsonElement tool in element.GetProperty("tools").EnumerateArray())
            {
                tools.Add(new Tool(
                    tool.GetProperty("name").GetString()!,
                    tool.GetProperty("sha256").GetString()!,
                    tool.GetProperty("bytes").GetInt64()));
            }
            return new Component(
                ComponentId,
                element.GetProperty("staged_path").GetString()!,
                element.GetProperty("catalog").GetProperty("name").GetString()!,
                tools.ToArray());
        }
        throw new InvalidOperationException(
            $"The Phonon pin at {manifest} records no '{ComponentId}' component; run build/Invoke-Checks.ps1.");
    }

    /// <summary>
    /// A direct `dotnet test` may pick up any copy of the bundle, so every tool the component
    /// pins is checked against the checked-in manifest before a test is allowed to treat it as
    /// the pinned tool.
    /// </summary>
    private static string VerifyAgainstPin(string directory, Component component)
    {
        foreach (Tool tool in component.Tools)
        {
            string path = Path.Combine(directory, tool.Name);
            if (!File.Exists(path))
            {
                throw new InvalidOperationException(
                    $"The Phonon runtime at {directory} holds no {tool.Name}; run build/Invoke-Checks.ps1 to stage it.");
            }

            using FileStream stream = File.OpenRead(path);
            string actual = Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(stream));
            if (actual != tool.Sha256 || new FileInfo(path).Length != tool.Bytes)
            {
                throw new InvalidOperationException(
                    $"The staged {tool.Name} at {path} is not the pinned tool; run build/Invoke-Checks.ps1 to reinstall it.");
            }
        }
        return directory;
    }

    private sealed record Tool(string Name, string Sha256, long Bytes);

    private sealed record Component(string Id, string StagedPath, string CatalogName, Tool[] Tools);

    private sealed record StagedRuntime(string Directory, Component Component);
}
