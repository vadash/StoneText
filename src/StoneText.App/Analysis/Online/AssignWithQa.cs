using System.Globalization;
using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts assign stage as a pure offline block: a scripted draft maps relative paragraph
/// numbers to speaker codes, an optional QA pass corrects the draft, and only roster codes that
/// resolve are returned by absolute sentence index. A failed draft or an unparsable answer
/// resolves no codes; a failed QA keeps the draft. Missing indices and unknown codes never leave
/// this module as speakers: the attribution module turns them into the narrator fallback.
/// </summary>
public static class AssignWithQa
{
    /// <summary>
    /// Attributes one block of sentences: drafts speakers, optionally corrects them with a QA
    /// pass, and keeps only resolved roster codes by absolute sentence index.
    /// </summary>
    /// <param name="characters">The roster in speaker-code list order.</param>
    /// <param name="nameToCode">The roster mapping from canonical name to speaker code.</param>
    /// <param name="blockSentences">The block sentences in relative order.</param>
    /// <param name="sentenceStartIndex">The absolute index of the first block sentence.</param>
    /// <param name="overlapSentences">Read-only context from the previous block, never assigned.</param>
    /// <param name="transport">
    /// One scripted answer per stage: the prompt plus the stage name ("assign" or "qa"),
    /// answering the assignments JSON or null on failure. A throw counts as a failure too.
    /// </param>
    /// <param name="useQa">True to correct the draft with a QA pass; false to keep the draft.</param>
    /// <param name="retryCount">The retries after the initial attempt, per stage call.</param>
    /// <returns>The resolved roster codes keyed by absolute sentence index; missing indices are absent.</returns>
    public static async Task<IReadOnlyDictionary<int, string>> AssignBlockAsync(
        IReadOnlyList<OnlineCharacter> characters,
        IReadOnlyDictionary<string, string> nameToCode,
        IReadOnlyList<string> blockSentences,
        int sentenceStartIndex = 0,
        IReadOnlyList<string>? overlapSentences = null,
        Func<IReadOnlyList<OnlinePromptMessage>, string, Task<string?>>? transport = null,
        bool useQa = false,
        int retryCount = 3)
    {
        string numberedParagraphs = PromptTopology.FormatNumberedParagraphs(blockSentences);
        IReadOnlyList<OnlinePromptMessage> draftPrompt =
            AssignPrompt.BuildAssignPrompt(characters, nameToCode, numberedParagraphs, overlapSentences);
        HashSet<string> rosterCodes = nameToCode.Values.ToHashSet(StringComparer.Ordinal);
        Dictionary<int, string>? draft =
            await TryCallAsync(draftPrompt, "assign", transport, rosterCodes, retryCount).ConfigureAwait(false);
        if (draft is null)
        {
            return new Dictionary<int, string>();
        }

        Dictionary<int, string> chosen = draft;
        if (useQa)
        {
            Dictionary<string, string> draftJson = draft.ToDictionary(
                entry => entry.Key.ToString(CultureInfo.InvariantCulture),
                entry => entry.Value,
                StringComparer.Ordinal);
            IReadOnlyList<OnlinePromptMessage> qaPrompt =
                QaPrompt.BuildQaPrompt(characters, nameToCode, numberedParagraphs, draftJson, overlapSentences);
            Dictionary<int, string>? corrected =
                await TryCallAsync(qaPrompt, "qa", transport, rosterCodes, retryCount).ConfigureAwait(false);
            if (corrected is not null)
            {
                chosen = corrected;
            }
        }

        var resolved = new Dictionary<int, string>();
        for (int relative = 0; relative < blockSentences.Count; relative++)
        {
            if (chosen.TryGetValue(relative, out string? code))
            {
                resolved[sentenceStartIndex + relative] = code;
            }
        }

        return resolved;
    }

    private static async Task<Dictionary<int, string>?> TryCallAsync(
        IReadOnlyList<OnlinePromptMessage> prompt,
        string stage,
        Func<IReadOnlyList<OnlinePromptMessage>, string, Task<string?>>? transport,
        IReadOnlySet<string> rosterCodes,
        int retryCount)
    {
        int attempts = Math.Max(0, retryCount) + 1;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            string? json;
            try
            {
                json = transport is null ? null : await transport(prompt, stage).ConfigureAwait(false);
            }
            catch (Exception)
            {
                continue;
            }

            if (json is null)
            {
                continue;
            }

            Dictionary<int, string>? map;
            try
            {
                map = ParseAssignments(json, rosterCodes);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                continue;
            }

            if (map is not null)
            {
                return map;
            }
        }

        return null;
    }

    private static Dictionary<int, string>? ParseAssignments(string json, IReadOnlySet<string> rosterCodes)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("assignments", out JsonElement assignments)
            || assignments.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Dictionary<int, string> map = new();
        foreach (JsonProperty entry in assignments.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.String
                || !int.TryParse(entry.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            {
                if (entry.Value.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                continue;
            }

            string code = entry.Value.GetString()!;
            if (rosterCodes.Contains(code))
            {
                map[index] = code;
            }
        }

        return map;
    }
}
