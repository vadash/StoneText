namespace StoneText.App.Analysis.Online;

/// <summary>
/// Counts the LLM entries online analysis may call: one non-blank line per entry in the
/// hand-edited .env JSONL beside the executable, read in line order. A missing or unreadable
/// file counts zero, so the source choice disables online instead of failing startup.
/// </summary>
internal sealed class LlmEntryCounter(string appDirectory)
{
    public int Count()
    {
        string path = Path.Combine(appDirectory, ".env");
        if (!File.Exists(path))
            return 0;
        try
        {
            return File.ReadLines(path).Count(line => line.Trim().Length > 0);
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
