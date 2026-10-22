namespace StoneText.App.Tests.Infrastructure;

/// <summary>Paths inside the repository's disposable .work root for all test artifacts.</summary>
internal static class WorkPaths
{
    internal static string RepoRoot { get; } = FindRepoRoot();

    internal static string WorkRoot { get; } = Path.Combine(RepoRoot, ".work");

    internal static string TestRunRoot { get; } = Path.Combine(WorkRoot, "test-run");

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
