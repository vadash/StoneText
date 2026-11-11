using System.Diagnostics;
using System.Globalization;

namespace StoneText.App.VoiceFix;

/// <summary>
/// The Settings screen's one-request proof that the env-loaded entry, endpoint, key, and model
/// answer. It uses the first entry only through the shared client — the client's same-entry schema
/// downgrade still applies, but no other entry is tried — and reports the outcome as one line.
/// It never reads or writes the book, the config, the env file, the analysis, or the cast.
/// </summary>
internal sealed class VoiceFixProbe(IReadOnlyList<VoiceFixEntry> entries, VoiceFixClient client)
{
    private const string BlockName = "probe";
    private const string UnreportedModel = "(model not reported)";

    /// <summary>
    /// Sends the fixed two-passage block through the first entry and returns the success line with
    /// the wall latency, the reported usage, and the model name the response reports. A failure
    /// escapes as the client's own <see cref="VoiceFixFailedException"/> so the Settings layer can
    /// show its message verbatim.
    /// </summary>
    internal async Task<string> RunAsync(CancellationToken cancellation)
    {
        if (entries.Count == 0)
        {
            throw new InvalidOperationException("LLM probe failed: no LLM entry is configured.");
        }

        (string prefix, VoiceFixUserBlock block, IReadOnlySet<string> roster) = VoiceFixPrompt.BuildProbe();
        var stopwatch = Stopwatch.StartNew();
        VoiceFixOutcome outcome = await client
            .FixBlockAsync(entries[0], prefix, block, roster, BlockName, null, cancellation)
            .ConfigureAwait(false);
        stopwatch.Stop();
        string model = outcome.ModelName ?? UnreportedModel;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"LLM ok \u2014 {stopwatch.ElapsedMilliseconds} ms \u2014 {outcome.PromptTokens} in / {outcome.CompletionTokens} out \u2014 {model}");
    }
}
