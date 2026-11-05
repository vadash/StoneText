using StoneText.App.Audio;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Resolves the pinned FFmpeg/FFprobe pair for the real-audio tests. The build checks export
/// STONETEXT_FFMPEG_DIR after installing the verified cache copy; a direct `dotnet test` falls
/// back to that same cache path or the published release. A missing pair is a named failure, not
/// a skipped test, because these proofs are the only real-encoder evidence.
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
            return FfmpegTools.ResolveFrom(fromEnvironment);

        string cache = Path.Combine(RepoRoot, ".work", "cache", "vendor", "ffmpeg", "bin");
        if (Directory.Exists(cache))
            return VerifyAgainstPin(FfmpegTools.ResolveFrom(cache));

        string release = Path.Combine(RepoRoot, ".work", "scratch", "release", "StoneText-win-x64");
        if (Directory.Exists(Path.Combine(release, "runtime", "ffmpeg")))
            return VerifyAgainstPin(FfmpegTools.Resolve(release));

        throw new InvalidOperationException(
            "The pinned FFmpeg pair is not staged. Run build/Invoke-Checks.ps1 (it installs the "
            + "verified cache copy and exports STONETEXT_FFMPEG_DIR), or build/Invoke-Checks.ps1 -Mode Publish -Manual.");
    }

    /// <summary>
    /// A direct `dotnet test` may pick up the cache copy; the tests must prove the encoder with
    /// the pinned pair, so each tool is checked against the checked-in manifest first.
    /// </summary>
    private static FfmpegTools VerifyAgainstPin(FfmpegTools tools)
    {
        string manifest = Path.Combine(RepoRoot, "build", "ffmpeg-manifest.json");
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifest));
        foreach (System.Text.Json.JsonElement tool in document.RootElement.GetProperty("tools").EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString()!;
            string path = Path.Combine(Path.GetDirectoryName(tools.FfmpegPath)!, name);
            string expected = tool.GetProperty("sha256").GetString()!;
            long bytes = tool.GetProperty("bytes").GetInt64();
            using FileStream stream = File.OpenRead(path);
            string actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
            if (actual != expected || new FileInfo(path).Length != bytes)
            {
                throw new InvalidOperationException(
                    $"The staged {name} at {path} is not the pinned tool; run build/Invoke-Checks.ps1 to reinstall it.");
            }
        }
        return tools;
    }
}
