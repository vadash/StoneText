using System.Diagnostics;
using System.Net.Http;
using System.Globalization;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The one-request first-entry probe behind the Settings Test LLM action: a fixed tiny
/// block through the pass's own extract request builder, sent through the first valid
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

    /// <summary>Builds the probe prompt through the extract pass's own request builder.</summary>
    public static IReadOnlyList<OnlinePromptMessage> BuildProbeMessages() =>
        ExtractPrompt.BuildExtractPrompt(ProbeText);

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
