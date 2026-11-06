using System.Text.Json;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Resolves the pinned Phonon CPU component (its tools, the quantized checkpoint, and the voice
/// catalog) for the real-synthesis tests. A PHONON_RUNTIME_DIR in the environment wins, so a gate
/// that exports one pins the copy under test; a direct `dotnet test` falls back to the cache copy
/// build/Invoke-Fetch.ps1 stages. The manifest names the component, its staged path, and its
/// tools; the staged copy must hold every tool. A missing runtime is a named failure rather than a
/// skipped test, because the real synthesis is the only evidence that ptts writes the audio the
/// provider declares.
/// </summary>
internal static class PhononRuntimeFixture
{
    internal const string EnvironmentVariable = "PHONON_RUNTIME_DIR";

    private const string ComponentId = "cpu";

    private static readonly Lazy<StagedRuntime> Resolved = new(Resolve);

    /// <summary>The staged component folder that holds the pinned tools, model, and catalog.</summary>
    public static string RuntimeDirectory => Resolved.Value.Directory;

    public static string ExecutablePath => Path.Combine(RuntimeDirectory, Resolved.Value.Component.Tools[0].Name);

    public static string CatalogPath => Path.Combine(RuntimeDirectory, Resolved.Value.Component.CatalogName);

    private static StagedRuntime Resolve()
    {
        Component component = ReadComponent();
        string? fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return new StagedRuntime(VerifyStaged(fromEnvironment, component), component);

        string cache = Path.Combine(WorkPaths.CacheRoot, "vendor", component.Id);
        return new StagedRuntime(VerifyStaged(cache, component), component);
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
            string stagedPath = element.GetProperty("staged_path").GetString()!;
            if (string.IsNullOrWhiteSpace(stagedPath))
            {
                throw new InvalidOperationException(
                    $"The Phonon pin at {manifest} records no staged path for '{ComponentId}'; run build/Invoke-Fetch.ps1.");
            }
            var tools = new List<Tool>();
            foreach (JsonElement tool in element.GetProperty("tools").EnumerateArray())
                tools.Add(new Tool(tool.GetProperty("name").GetString()!));
            if (tools.Count == 0)
            {
                throw new InvalidOperationException(
                    $"The Phonon pin at {manifest} records no tools for '{ComponentId}'; run build/Invoke-Fetch.ps1.");
            }
            return new Component(
                ComponentId,
                stagedPath,
                element.GetProperty("catalog").GetProperty("name").GetString()!,
                tools.ToArray());
        }
        throw new InvalidOperationException(
            $"The Phonon pin at {manifest} records no '{ComponentId}' component; run build/Invoke-Fetch.ps1.");
    }

    /// <summary>
    /// The staged folder must exist and hold every tool the component pins, so a stale or partial
    /// copy fails by name before a test treats it as the pinned runtime.
    /// </summary>
    private static string VerifyStaged(string directory, Component component)
    {
        if (!Directory.Exists(directory))
        {
            throw new InvalidOperationException(
                $"The Phonon runtime is not staged at {directory} (the manifest pins '{component.StagedPath}'); "
                + "run build/Invoke-Fetch.ps1 to stage the cached component.");
        }
        foreach (Tool tool in component.Tools)
        {
            string path = Path.Combine(directory, tool.Name);
            if (!File.Exists(path))
            {
                throw new InvalidOperationException(
                    $"The Phonon runtime at {directory} holds no {tool.Name}; run build/Invoke-Fetch.ps1 to stage it.");
            }
        }
        return directory;
    }

    private sealed record Tool(string Name);

    private sealed record Component(string Id, string StagedPath, string CatalogName, Tool[] Tools);

    private sealed record StagedRuntime(string Directory, Component Component);
}
