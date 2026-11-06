using StoneText.App.Audio;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Resolves the pinned FFmpeg/FFprobe pair for the real-audio tests. build/Invoke-Test.ps1
/// exports STONETEXT_FFMPEG_DIR after build/Invoke-Fetch.ps1 installs the cache copy; a direct
/// `dotnet test` falls back to that same cache path. A missing pair is a named failure, not a
/// skipped test, because these proofs are the only real-encoder evidence.
/// </summary>
internal static class FfmpegFixture
{
    private static readonly Lazy<FfmpegTools> Resolved = new(Resolve);

    public static FfmpegTools Tools => Resolved.Value;

    public static string RepoRoot => WorkPaths.RepoRoot;

    public static string FixtureWav => Path.Combine(RepoRoot, "tests", "fixtures", "audio", "preview-fixture.wav");

    private static FfmpegTools Resolve()
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable("STONETEXT_FFMPEG_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return VerifyToolsPresent(FfmpegTools.ResolveFrom(fromEnvironment));

        string cache = Path.Combine(WorkPaths.CacheRoot, "vendor", "ffmpeg", "bin");
        if (Directory.Exists(cache))
            return VerifyToolsPresent(FfmpegTools.ResolveFrom(cache));

        throw new InvalidOperationException(
            "The pinned FFmpeg pair is not staged. Run build/Invoke-Fetch.ps1 or build/Invoke-Test.ps1.");
    }

    /// <summary>
    /// Every tool the checked-in manifest names must exist in the resolved folder, so a stale or
    /// partial copy fails by name before a test treats it as the pinned pair.
    /// </summary>
    private static FfmpegTools VerifyToolsPresent(FfmpegTools tools)
    {
        string manifest = Path.Combine(RepoRoot, "build", "ffmpeg-manifest.json");
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifest));
        string directory = Path.GetDirectoryName(tools.FfmpegPath)!;
        foreach (System.Text.Json.JsonElement tool in document.RootElement.GetProperty("tools").EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString()!;
            string path = Path.Combine(directory, name);
            if (!File.Exists(path))
            {
                throw new InvalidOperationException(
                    $"The staged FFmpeg pair at {directory} holds no {name}; run build/Invoke-Fetch.ps1 or build/Invoke-Test.ps1.");
            }
        }
        return tools;
    }
}
