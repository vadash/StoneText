using Serilog;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// Counts the LLM entries online analysis may call: one non-blank line per entry in the
/// hand-edited .env JSONL beside the executable, read in line order. A missing or unreadable
/// file counts zero, so the source choice disables online instead of failing startup.
/// </summary>
internal sealed class LlmEntryCounter(string appDirectory)
{
    private static readonly ILogger Log = Serilog.Log.ForContext<LlmEntryCounter>();

    public int Count()
    {
        string path = Path.Combine(appDirectory, ".env");
        if (!File.Exists(path))
            return 0;
        try
        {
            return File.ReadLines(path).Count(line => line.Trim().Length > 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(
                exception,
                "Online entries {OnlineEvent}: could not read {Path}; online analysis stays disabled.",
                "entries-unreadable",
                path);
            return 0;
        }
    }
}
