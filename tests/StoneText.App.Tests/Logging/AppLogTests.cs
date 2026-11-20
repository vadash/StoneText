using Serilog.Core;
using StoneText.App.Logging;
using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Logging;

/// <summary>
/// The log module's observable behaviour against real files: the daily file shape, the level
/// threshold, and the retention window. Template text and package versions are not asserted.
/// </summary>
public sealed class AppLogTests
{
    [Fact]
    public void Create_Names_The_Daily_File_By_Date_And_Stores_The_Event()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("applog");

        using (Logger logger = AppLog.Create(Config(dataRoot, LogLevelSetting.Error), dataRoot))
        {
            logger.Error("daily file probe");
        }

        string logDirectory = Path.Combine(dataRoot, "logs");
        string[] files = Directory.GetFiles(logDirectory, "stonetext-*.log");
        string file = Assert.Single(files);
        Assert.Matches(@"^stonetext-\d{8}\.log$", Path.GetFileName(file));
        Assert.Contains("daily file probe", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_At_Error_Still_Keeps_Information_On_Disk()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("applog");

        using (Logger logger = AppLog.Create(Config(dataRoot, LogLevelSetting.Error), dataRoot))
        {
            logger.Information("information probe");
            logger.Error("error probe");
        }

        string text = ReadOnlyLog(dataRoot);
        Assert.Contains("information probe", text, StringComparison.Ordinal);
        Assert.Contains("error probe", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_At_Error_Drops_Debug()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("applog");

        using (Logger logger = AppLog.Create(Config(dataRoot, LogLevelSetting.Error), dataRoot))
        {
            logger.Error("error probe");
            logger.Debug("debug probe");
        }

        string text = ReadOnlyLog(dataRoot);
        Assert.Contains("error probe", text, StringComparison.Ordinal);
        Assert.DoesNotContain("debug probe", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_At_Debug_Keeps_Debug()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("applog");

        using (Logger logger = AppLog.Create(Config(dataRoot, LogLevelSetting.Debug), dataRoot))
        {
            logger.Debug("debug probe");
        }

        string text = ReadOnlyLog(dataRoot);
        Assert.Contains("debug probe", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_At_Info_Keeps_Information()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("applog");

        using (Logger logger = AppLog.Create(Config(dataRoot, LogLevelSetting.Info), dataRoot))
        {
            logger.Information("information probe");
        }

        string text = ReadOnlyLog(dataRoot);
        Assert.Contains("information probe", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_Retains_The_Seven_Newest_Daily_Files()
    {
        string dataRoot = WorkPaths.NewCaseDirectory("applog");
        string logDirectory = Path.Combine(dataRoot, "logs");
        Directory.CreateDirectory(logDirectory);

        string[] seeded = Enumerable.Range(0, 10)
            .Select(offset => $"stonetext-{DateTime.Today.AddDays(-offset):yyyyMMdd}.log")
            .ToArray();
        foreach (string name in seeded)
        {
            string path = Path.Combine(logDirectory, name);
            File.WriteAllText(path, "retention seed");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-Array.IndexOf(seeded, name)));
        }

        using (Logger logger = AppLog.Create(Config(dataRoot, LogLevelSetting.Error), dataRoot))
        {
            logger.Error("retention probe");
        }

        string[] remaining = Directory.GetFiles(logDirectory, "stonetext-*.log")
            .Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] expected = seeded.Take(7).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, remaining);
    }

    private static string ReadOnlyLog(string dataRoot)
    {
        string[] files = Directory.GetFiles(Path.Combine(dataRoot, "logs"), "stonetext-*.log");
        string file = Assert.Single(files);
        return File.ReadAllText(file);
    }

    private static AppConfig Config(string dataRoot, LogLevelSetting level) => new(
        dataRoot,
        EdgeConcurrency: 2,
        PhononCpuThreads: -1,
        PhononGpuRequests: 2,
        PhononDevice.Cpu,
        OmniVoiceGpuRequests: 2,
        ExportConcurrency: 4,
        ExportBitrateBps: 48_000,
        ExportCompressionLevel: 7,
        SentenceGapMs: 200,
        ParagraphGapMs: 600,
        LogLevel: level,
        Voices: Array.Empty<VoicePreference>(),
        RememberedVoices: Array.Empty<RememberedVoice>());
}
