using StoneText.App.Analysis;

namespace StoneText.App.Analysis.Online;

/// <summary>
/// The attribution seam between the splitter and the result: sentence indices map to the
/// splitter's source spans, so dialogue attribution carries offsets without substring search.
/// Overlap lines never take a speaker; unresolvable entries fall back to narrator.
/// </summary>
public static class AttributionAdapter
{
    /// <summary>The speaker every unassigned or unresolvable sentence falls back to.</summary>
    public const string Narrator = "narrator";

    /// <summary>
    /// Maps speaker names to their sentence spans in source order.
    /// </summary>
    /// <param name="sentences">The splitter sentences in absolute index order.</param>
    /// <param name="speakerBySentence">The speaker per absolute sentence index.</param>
    /// <param name="codeToName">Optional roster mapping from speaker code back to canonical name; a value that is not a resolvable code falls back to narrator.</param>
    /// <returns>One ordered span list per speaker name.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<SourceSpan>> AttachSpeakers(
        IReadOnlyList<SplitSentence> sentences,
        IReadOnlyDictionary<int, string> speakerBySentence,
        IReadOnlyDictionary<string, string>? codeToName = null)
    {
        Dictionary<string, List<SourceSpan>> grouped = new(StringComparer.Ordinal);
        foreach ((int index, string speaker) in speakerBySentence.OrderBy(entry => entry.Key))
        {
            if (index < 0 || index >= sentences.Count)
            {
                continue;
            }

            string name = speaker;
            if (codeToName is not null)
            {
                name = codeToName.TryGetValue(speaker, out string? resolved) ? resolved : Narrator;
            }

            if (!grouped.TryGetValue(name, out List<SourceSpan>? spans))
            {
                spans = [];
                grouped[name] = spans;
            }

            spans.Add(sentences[index].Span);
        }

        return grouped.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<SourceSpan>)entry.Value.AsReadOnly(),
            StringComparer.Ordinal);
    }
}
