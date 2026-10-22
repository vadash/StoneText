using StoneText.App.Analysis;

namespace StoneText.App.ViewModels;

/// <summary>One read-only review row: rank, name, passage count, aliases, and a sample.</summary>
internal sealed class CharacterReviewRowViewModel(CharacterReview character, int rank)
{
    public int Rank { get; } = rank;

    public string Name => character.DisplayName;

    public int PassageCount => character.PassageCount;

    public string Aliases => string.Join(", ", character.Aliases);

    public string Sample => character.Samples.Count > 0 ? character.Samples[0] : "";

    public string Summary
    {
        get
        {
            var text = new System.Text.StringBuilder();
            text.Append(Rank).Append(". ").Append(Name).Append(" — ")
                .Append(PassageCount).Append(PassageCount == 1 ? " dialogue passage" : " dialogue passages");
            if (Aliases.Length > 0)
                text.Append(" — aliases: ").Append(Aliases);
            if (Sample.Length > 0)
                text.Append(" — e.g. \"").Append(Sample).Append('"');
            return text.ToString();
        }
    }
}
