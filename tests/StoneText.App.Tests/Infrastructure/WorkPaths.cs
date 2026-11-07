namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Paths inside the repository's disposable .work root: the build cache root that survives a
/// scratch clear, and the scratch root that holds disposable run output.
/// </summary>
internal static class WorkPaths
{
    internal static string RepoRoot { get; } = FindRepoRoot();

    internal static string WorkRoot { get; } = Path.Combine(RepoRoot, ".work");

    /// <summary>Build caches shared with the build kit; they survive a scratch clear.</summary>
    internal static string CacheRoot { get; } = Path.Combine(WorkRoot, "cache");

    /// <summary>The staged worker tree: runtime, models, and workers materialized by build/Invoke-Fetch.ps1.</summary>
    internal static string CacheWorker { get; } = Path.Combine(CacheRoot, "worker");

    /// <summary>Disposable run output.</summary>
    internal static string ScratchRoot { get; } = Path.Combine(WorkRoot, "scratch");

    internal static string TestRunRoot { get; } = Path.Combine(ScratchRoot, "test-run");

    /// <summary>Stable child-build area for test-spawned MSBuild projects; reused incrementally.</summary>
    internal static string ChildBuildRoot { get; } = Path.Combine(ScratchRoot, "tmp", "tests");

    internal static string NewCaseDirectory(string label)
    {
        string dir = Path.Combine(TestRunRoot, $"{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException($"Could not locate the repository root from {AppContext.BaseDirectory}");
    }
}
