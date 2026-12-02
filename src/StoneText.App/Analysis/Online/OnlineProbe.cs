using System.Diagnostics;
using System.Net.Http;
using System.Globalization;
using StoneText.App.BookProcessing;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The one-request first-entry probe behind the Settings Test LLM action: a fixed tiny
/// block through the pass's own Stage 1 request builder, sent through the first valid
/// entry only. A failure on that entry is reported under its own name; the next entry
/// is never touched. The probe writes nothing: the returned line is its only effect.
/// </summary>
public static class OnlineProbe
{
    /// <summary>The block name every probe failure carries.</summary>
    public const string BlockName = "probe/block-0";

    /// <summary>The fixed tiny probe block: three sentences with one dialogue passage.</summary>
    public const string ProbeText =
        "Morning light filled the kitchen. \"Did you sleep well?\" Mara asked. Jon nodded and poured the tea.";

    /// <summary>Builds the Stage 1 probe prompt from one fixed chapter block.</summary>
    public static IReadOnlyList<OnlinePromptMessage> BuildProbeMessages()
    {
        IReadOnlyList<ChapterBlock> blocks = ChapterBlockPlanner.Plan([new Chapter(0, ProbeText)]);
        return StageOnePrompt.BuildMessages(blocks[0]);
    }

    /// <summary>
    /// Runs the probe once through the first entry in line order and formats the one
    /// success line with the response-reported model, the latency, and the token counts.
    /// </summary>
    public static async Task<string> RunAsync(
        HttpClient http,
        IReadOnlyList<OnlineEntry> entries,
        string appDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(appDirectory);
        using OnlineWireClient wire = new(http, entries, 1, appDirectory);
        var watch = Stopwatch.StartNew();
        OnlineWireClient.ProbeOutcome outcome = await wire
            .ProbeFirstEntryAsync(BuildProbeMessages(), BlockName, cancellationToken)
            .ConfigureAwait(false);
        watch.Stop();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"LLM ok \u2014 {watch.ElapsedMilliseconds} ms \u2014 {outcome.InputTokens} in / {outcome.OutputTokens} out \u2014 {outcome.Model}");
    }
}
