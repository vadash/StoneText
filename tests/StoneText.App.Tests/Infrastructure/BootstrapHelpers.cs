namespace StoneText.App.Tests.Infrastructure;

internal static class BootstrapHelpers
{
    internal static string AppExePath => Path.Combine(AppContext.BaseDirectory, "StoneText.exe");

    internal static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "config.json");

    internal static string ValidConfig(string dataRoot) =>
        $$"""
        {
          "schema_version": 8,
          "data_root": "{{dataRoot.Replace('\\', '/')}}",
          "edge": { "concurrency": 2 },
          "phonon": { "device": "cpu", "cpu_threads": 3, "gpu_requests": 2 },
          "omnivoice": { "gpu_requests": 2 },
          "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7, "sentence_gap_ms": 200, "paragraph_gap_ms": 600, "chapter_gap_ms": 5000 },
          "log": { "level": "error" }
        }
        """;

    internal static void WriteConfig(string json) => File.WriteAllText(ConfigPath, json);

    /// <summary>
    /// The valid config with the log section removed, so the refusal names the required level.
    /// The section is the last property, so its line leaves with the comma that followed the one
    /// above it.
    /// </summary>
    internal static string ConfigWithoutLog(string dataRoot)
    {
        string withoutSection = string.Join(
            '\n',
            ValidConfig(dataRoot)
                .Split('\n')
                .Where(line => !line.Contains("\"log\"", StringComparison.Ordinal)));
        return withoutSection.Replace(
            "\"chapter_gap_ms\": 5000 },", "\"chapter_gap_ms\": 5000 }", StringComparison.Ordinal);
    }

    /// <summary>True when no process holds the DATA root lock file exclusively.</summary>
    internal static bool CanOpenLockExclusively(string dataRoot)
    {
        try
        {
            using var stream = new FileStream(
                Path.Combine(dataRoot, ".stonetext.lock"),
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None);
            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
