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
    /// The seed comes from the roster itself, so every block of a run sees the same code for
    /// the same character. This is the only code map; prompts and attribution both read it.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> NameToCode(IReadOnlyList<OnlineCharacter> roster)
    {
        string rosterSeed = string.Join("\u001f", roster.Select(character => character.CanonicalName));
        int width = roster.Count >= 36 ? 2 : 1;
        string[] codes = PromptTopology.ShuffledCodes(
                width, roster.Count, PromptTopology.StableHash(rosterSeed), uppercase: true)
            .ToArray();
        var nameToCode = new Dictionary<string, string>(roster.Count, StringComparer.Ordinal);
        for (int index = 0; index < roster.Count; index++)
        {
            nameToCode[roster[index].CanonicalName] = codes[index];
        }

        return nameToCode;
    }

    /// Projects resolved roster codes into ranked review rows after deterministic span surgery.
    /// Every sentence absent from the map, carrying an unknown code, or pointing outside the
    /// sentence list becomes a narrator span. Quote-overlapping spans keep their votes, and a
    /// roster character without resolved sentences contributes no row.
    internal static AnalysisResult Build(
        IReadOnlyList<SplitSentence> sentences,
        IReadOnlyList<OnlineCharacter> roster,
        IReadOnlyDictionary<int, string> speakerBySentence)
    {
        Dictionary<string, string> codeToName = NameToCode(roster)
            .ToDictionary(entry => entry.Value, entry => entry.Key, StringComparer.Ordinal);
        List<CharacterReview> characters = roster.Select(character => new CharacterReview(
            character.CanonicalName,
            character.CanonicalName,
            0,
            character.Variations
                .Where(variation => !string.Equals(variation, character.CanonicalName, StringComparison.Ordinal))
                .ToArray(),
            [],
            [],
            [character.CanonicalName],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, string> { [character.CanonicalName] = character.Gender },
            new Dictionary<string, CastingPreference>())).ToList();
        Dictionary<string, CharacterReview> characterByName = characters
            .ToDictionary(character => character.CharacterId, StringComparer.Ordinal);
        List<SourceSpan> quoteSpans = QuoteSpans(sentences);
        List<VotedSpan> votedSpans = [];
        bool attributed = false;
        for (int index = 0; index < sentences.Count; index++)
        {
            CharacterReview? character = null;
            if (speakerBySentence.TryGetValue(index, out string? code)
                && code is not null
                && codeToName.TryGetValue(code, out string? name)
                && name is not null)
            {
                character = characterByName[name];
                attributed = true;
            }

            votedSpans.Add(new VotedSpan(sentences[index].Span, character));
        }

        if (!attributed)
        {
            throw new NoAttributionException();
        }

        IReadOnlyList<VotedSpan> surgered = SpanSurgery.Apply(votedSpans, quoteSpans);
        Dictionary<SourceSpan, int> sentenceIndexBySpan = sentences
            .Select((sentence, index) => (sentence.Span, index))
            .ToDictionary(entry => entry.Span, entry => entry.index);
        var indicesByName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        List<SourceSpan> unknownSpans = [];
        foreach (VotedSpan voted in surgered)
        {
            if (voted.Character is null)
            {
                unknownSpans.Add(voted.Span);
                continue;
            }

            if (!indicesByName.TryGetValue(voted.Character.CharacterId, out List<int>? indices))
            {
                indices = [];
                indicesByName[voted.Character.CharacterId] = indices;
            }

            indices.Add(sentenceIndexBySpan[voted.Span]);
        }

        List<CharacterReview> rows = [];
        foreach (CharacterReview character in characters)
        {
            if (!indicesByName.TryGetValue(character.CharacterId, out List<int>? indices))
            {
                continue;
            }

            List<SourceSpan> spans = indices.Select(index => sentences[index].Span).ToList();
            rows.Add(character with
            {
                PassageCount = spans.Count,
                Samples = indices.Take(3).Select(index => sentences[index].Text).ToArray(),
                Spans = spans,
            });
        }

        return AnalysisResult.FromRows(rows, unknownSpans);
    }

    private static List<SourceSpan> QuoteSpans(IReadOnlyList<SplitSentence> sentences)
    {
        List<SourceSpan> quoteSpans = [];
        bool inQuote = false;
        int? quoteChapter = null;
        foreach (SplitSentence sentence in sentences)
        {
            if (quoteChapter != sentence.Span.SpineIndex)
            {
                inQuote = false;
                quoteChapter = sentence.Span.SpineIndex;
            }

            bool overlapsQuote = inQuote;
            for (int index = 0; index < sentence.Text.Length; index++)
            {
                char character = sentence.Text[index];
                bool apostrophe = character is '\'' or '’'
                    && (index == 0
                        || !char.IsLetterOrDigit(sentence.Text[index - 1])
                        || index + 1 == sentence.Text.Length
                        || !char.IsLetterOrDigit(sentence.Text[index + 1]));
                if (character is '"' or '“' or '”' or '«' or '»' or '„' or '‘' or '‹' or '›'
                    || apostrophe)
                {
                    inQuote = !inQuote;
                    overlapsQuote = true;
                }
            }

            if (overlapsQuote)
            {
                quoteSpans.Add(sentence.Span);
            }
        }

        return quoteSpans;
    }

}

/// <summary>
/// The module's hard failure when no sentence resolved to a roster character. The message stays
/// block-neutral; the runner names the assign block when it turns this into a visible failure.
/// </summary>
internal sealed class NoAttributionException()
    : Exception("Online analysis attributed no sentences to any character.");
