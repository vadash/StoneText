using System.Text.Json;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The edgetts assign stage as a pure offline block: a scripted draft maps hashed paragraph keys
/// to speaker codes, an optional QA pass corrects the draft, and only roster codes that resolve
/// are returned by absolute sentence index. Sentences a caller marks unassignable, such as those
/// from a paragraph with no quoted dialogue, render as bare narration context lines with no key,
/// so the answer cannot name them and they stay unattributed. An answer may map a key to the
/// reserved narrator code as a deliberate abstention. A failed draft or an unparsable answer
/// resolves no codes; a failed QA keeps the draft. A stage call is usable only when at least 90% of its
/// returned assignments name a sent key and a roster code or the narrator code; below that the
/// call fails into the retry. Residue above the gate drops, and the attribution module turns
/// missing indices and narrator codes into the narrator fallback.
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
    /// <param name="blockIndex">The zero-based block in the run; seeds this block's sentence keys.</param>
    /// <param name="assignable">
    /// One flag per block sentence; false sentences render as bare narration lines with no key.
    /// A null list keys every sentence.
    /// </param>
    /// <param name="chapters">
    /// The source chapters the block touches. A roster entry flagged for any of them renders the
    /// point-of-view label in the speaker code list; a null set renders no labels.
    /// </param>
    /// <returns>The resolved roster codes keyed by absolute sentence index; missing indices are absent.</returns>
    public static async Task<IReadOnlyDictionary<int, string>> AssignBlockAsync(
        IReadOnlyList<OnlineCharacter> characters,
        IReadOnlyDictionary<string, string> nameToCode,
        IReadOnlyList<string> blockSentences,
        int sentenceStartIndex = 0,
        IReadOnlyList<string>? overlapSentences = null,
        Func<IReadOnlyList<OnlinePromptMessage>, string, Task<string?>>? transport = null,
        bool useQa = false,
        int retryCount = 3,
        int blockIndex = 0,
        IReadOnlyList<bool>? assignable = null,
        IReadOnlySet<int>? chapters = null)
    {
        if (assignable is not null && assignable.Count != blockSentences.Count)
        {
            throw new ArgumentException("Each block sentence needs exactly one assignable flag.", nameof(assignable));
        }

        List<int> keyedIndices = new(blockSentences.Count);
        List<string> keyedSentences = new(blockSentences.Count);
        for (int relative = 0; relative < blockSentences.Count; relative++)
        {
            if (assignable is not null && !assignable[relative])
            {
                continue;
            }

            keyedIndices.Add(relative);
            keyedSentences.Add(blockSentences[relative]);
        }

        if (keyedSentences.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        IReadOnlyList<string> sentenceKeys =
            PromptTopology.BuildSentenceKeys(blockIndex, keyedSentences.Count, overlapSentences);
        var keyToIndex = new Dictionary<string, int>(keyedSentences.Count, StringComparer.Ordinal);
        for (int keyed = 0; keyed < keyedSentences.Count; keyed++)
        {
            keyToIndex[sentenceKeys[keyed]] = sentenceStartIndex + keyedIndices[keyed];
        }

        var numberedKeys = new List<string?>(blockSentences.Count);
        int keyCursor = 0;
        for (int relative = 0; relative < blockSentences.Count; relative++)
        {
            numberedKeys.Add(assignable is not null && !assignable[relative]
                ? null
                : sentenceKeys[keyCursor++]);
        }

        string numberedParagraphs = PromptTopology.FormatNumberedParagraphs(blockSentences, numberedKeys);
        IReadOnlyList<OnlinePromptMessage> draftPrompt =
            AssignPrompt.BuildAssignPrompt(characters, nameToCode, numberedParagraphs, overlapSentences, chapters: chapters);
        HashSet<string> rosterCodes = nameToCode.Values.ToHashSet(StringComparer.Ordinal);
        Dictionary<string, string>? draft = await TryCallAsync(
            draftPrompt,
            "assign",
            transport,
            keyToIndex,
            rosterCodes,
            retryCount).ConfigureAwait(false);
        if (draft is null)
        {
            return new Dictionary<int, string>();
        }

        Dictionary<string, string> chosen = draft;
        if (useQa)
        {
            IReadOnlyList<OnlinePromptMessage> qaPrompt =
                QaPrompt.BuildQaPrompt(characters, nameToCode, numberedParagraphs, draft, overlapSentences, chapters: chapters);
            Dictionary<string, string>? corrected = await TryCallAsync(
                qaPrompt,
                "qa",
                transport,
                keyToIndex,
                rosterCodes,
                retryCount).ConfigureAwait(false);
            if (corrected is not null)
            {
                chosen = corrected;
            }
        }

        var resolved = new Dictionary<int, string>(chosen.Count);
        foreach ((string key, string code) in chosen)
        {
            resolved[keyToIndex[key]] = code;
        }

        return resolved;
    }

    private static async Task<Dictionary<string, string>?> TryCallAsync(
        IReadOnlyList<OnlinePromptMessage> prompt,
        string stage,
        Func<IReadOnlyList<OnlinePromptMessage>, string, Task<string?>>? transport,
        IReadOnlyDictionary<string, int> keyToIndex,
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

            Dictionary<string, string>? map;
            try
            {
                map = ParseAssignments(json, keyToIndex, rosterCodes);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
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

    private static Dictionary<string, string>? ParseAssignments(
        string json,
        IReadOnlyDictionary<string, int> keyToIndex,
        IReadOnlySet<string> rosterCodes)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("assignments", out JsonElement assignments)
            || assignments.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Dictionary<string, string> map = new(StringComparer.Ordinal);
        int total = 0;
        int valid = 0;
        foreach (JsonProperty entry in assignments.EnumerateObject())
        {
            total++;
            if (entry.Value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string code = entry.Value.GetString()!;
            // N is a deliberate abstention, not an invented code, so it counts toward the gate.
            bool knownCode = rosterCodes.Contains(code)
                || string.Equals(code, PromptTopology.NarratorCode, StringComparison.Ordinal);
            if (!keyToIndex.ContainsKey(entry.Name) || !knownCode)
            {
                continue;
            }

            map[entry.Name] = code;
            valid++;
        }

        // Below 90% the answer is mostly invented, so fail the call and let the retry ask again.
        if (total > 0 && valid * 10 < total * 9)
        {
            return null;
        }

        return map;
    }
}
