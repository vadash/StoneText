using StoneText.App.Analysis;

namespace StoneText.App.ViewModels;

/// <summary>
/// One read-only review row: rank, name, passage count, aliases, and up to three
/// source-span dialogue samples taken verbatim from the book text.
/// </summary>
internal sealed class CharacterReviewRowViewModel(CharacterReview character, int rank)
{
    private const int MaxSamples = 3;

    public int Rank { get; } = rank;

    public string Name => character.DisplayName;

    public int PassageCount => character.PassageCount;

    public string Aliases => string.Join(", ", character.Aliases);

    /// <summary>Up to three dialogue samples, each the exact source text of one mapped span.</summary>
    public IReadOnlyList<string> Samples =>
        character.Samples.Count <= MaxSamples ? character.Samples : character.Samples.Take(MaxSamples).ToArray();

    public string Summary
    {
        get
        {
            var text = new System.Text.StringBuilder();
            text.Append(Rank).Append(". ").Append(Name).Append(" — ")
                .Append(PassageCount).Append(PassageCount == 1 ? " dialogue passage" : " dialogue passages");
            if (Aliases.Length > 0)
                text.Append(" — aliases: ").Append(Aliases);
            return text.ToString();
        }
    }
}
