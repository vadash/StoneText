using StoneText.App.Analysis;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The pure attribution module between the splitter and the review: it owns the hashed roster
/// code map, the narrator fallback, sentence-to-span grouping, the Review-row projection,
/// unknown spans, and the roster gender tag as casting evidence. It never calls the wire and
/// never round-trips through JSON, so a resolved code lands directly on the row it names.
/// </summary>
internal static class OnlineAttribution
{
    /// <summary>The role every sentence without a resolved roster code falls back to.</summary>
    internal const string Narrator = "narrator";

    /// <summary>
    /// The roster's canonical-name-to-code map. Codes are shuffled single uppercase base36
    /// characters, widened to two characters when the roster cannot fit one-character codes.
    /// The narrator code is reserved, so no character can take it. The seed comes from the
    /// roster itself, so every block of a run sees the same code for the same character.
    /// This is the only code map; prompts and attribution both read it.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> NameToCode(IReadOnlyList<OnlineCharacter> roster)
    {
        string rosterSeed = string.Join("\u001f", roster.Select(character => character.CanonicalName));
        int width = roster.Count >= 36 ? 2 : 1;
        string[] codes = PromptTopology.ShuffledCodes(
                width, roster.Count + 1, PromptTopology.StableHash(rosterSeed), uppercase: true)
            .Where(code => !string.Equals(code, PromptTopology.NarratorCode, StringComparison.Ordinal))
            .Take(roster.Count)
            .ToArray();
        var nameToCode = new Dictionary<string, string>(roster.Count, StringComparer.Ordinal);
        for (int index = 0; index < roster.Count; index++)
        {
            nameToCode[roster[index].CanonicalName] = codes[index];
        }

        return nameToCode;
    }

    /// <summary>
    /// Projects resolved roster codes into ranked review rows. Every sentence absent from the map,
    /// carrying an unknown code, or pointing outside the sentence list becomes a narrator span.
    /// A roster character without resolved sentences contributes no row.
    /// </summary>
    internal static AnalysisResult Build(
        IReadOnlyList<SplitSentence> sentences,
        IReadOnlyList<OnlineCharacter> roster,
        IReadOnlyDictionary<int, string> speakerBySentence)
    {
        Dictionary<string, string> codeToName = NameToCode(roster)
            .ToDictionary(entry => entry.Value, entry => entry.Key, StringComparer.Ordinal);
        Dictionary<string, OnlineCharacter> byName = roster
            .ToDictionary(character => character.CanonicalName, StringComparer.Ordinal);
        var spansByName = new Dictionary<string, List<SourceSpan>>(StringComparer.Ordinal);
        var indicesByName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        List<SourceSpan> unknownSpans = [];
        for (int index = 0; index < sentences.Count; index++)
        {
            if (!speakerBySentence.TryGetValue(index, out string? code)
                || code is null
                || !codeToName.TryGetValue(code, out string? name)
                || name is null)
            {
                unknownSpans.Add(sentences[index].Span);
                continue;
            }

            if (!spansByName.TryGetValue(name, out List<SourceSpan>? spans))
            {
                spans = [];
                spansByName[name] = spans;
                indicesByName[name] = [];
            }

            spans.Add(sentences[index].Span);
            indicesByName[name].Add(index);
        }

        if (spansByName.Count == 0)
        {
            throw new NoAttributionException();
        }

        List<CharacterReview> characters = [];
        foreach (OnlineCharacter character in roster)
        {
            if (!spansByName.TryGetValue(character.CanonicalName, out List<SourceSpan>? spans))
            {
                continue;
            }

            List<int> indices = indicesByName[character.CanonicalName];
            characters.Add(new CharacterReview(
                character.CanonicalName,
                character.CanonicalName,
                spans.Count,
                character.Variations
                    .Where(variation => !string.Equals(variation, character.CanonicalName, StringComparison.Ordinal))
                    .ToArray(),
                indices.Take(3).Select(index => sentences[index].Text).ToArray(),
                spans,
                [character.CanonicalName],
                new Dictionary<string, IReadOnlyDictionary<string, int>>(),
                new Dictionary<string, string> { [character.CanonicalName] = character.Gender },
                new Dictionary<string, CastingPreference>()));
        }

        return AnalysisResult.FromRows(characters, unknownSpans);
    }
}

/// <summary>
/// The module's hard failure when no sentence resolved to a roster character. The message stays
/// block-neutral; the runner names the assign block when it turns this into a visible failure.
/// </summary>
internal sealed class NoAttributionException()
    : Exception("Online analysis attributed no sentences to any character.");
