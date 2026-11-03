using StoneText.App.Edge;
using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>
/// One provider column of the voice picker: the provider's identity, whether it can run, and its
/// female section above its male section. The Edge flag lets the view pick the themed header band
/// without reading text. Columns are built once per rebuild, so the sections' rows are fixed lists.
/// An unavailable provider keeps its column so the picker has one fixed three-column shape: the
/// column is disabled, carries no rows, and states the provider's own reason.
/// </summary>
internal sealed class CastingPickColumnViewModel(
    string provider,
    bool isAvailable,
    string? unavailableReason,
    IReadOnlyList<CastingRowViewModel> femaleRows,
    IReadOnlyList<CastingRowViewModel> maleRows)
{
    /// <summary>The user-visible column name: the provider label. The sections add the gender.</summary>
    public string Title { get; } = VoiceDisplay.ProviderLabel(provider);

    public string Provider { get; } = provider;

    /// <summary>Whether Edge owns the column, which the view shows as the Edge band tint.</summary>
    public bool IsEdgeProvider { get; } = provider == EdgeProvider.ProviderId;

    /// <summary>Whether the provider declared at startup that it can synthesize here.</summary>
    public bool IsAvailable { get; } = isAvailable;

    /// <summary>The header's reason line shows only while the provider cannot run.</summary>
    public bool IsUnavailable => !IsAvailable;

    /// <summary>
    /// Whether the view offers the column. An unavailable provider's column stays in place, so the
    /// picker keeps one slot per provider, and is disabled rather than removed.
    /// </summary>
    public bool IsEnabled => IsAvailable;

    /// <summary>
    /// The user-visible reason an unavailable column is disabled, prefixed so the header can show
    /// it as one line; empty when the provider is available.
    /// </summary>
    public string UnavailableReason { get; } = isAvailable
        ? ""
        : "Unavailable: " + (unavailableReason ?? "no reason given");

    /// <summary>The sections in display order: female above male, one column per provider.</summary>
    public IReadOnlyList<CastingPickSectionViewModel> Sections { get; } =
    [
        new(provider, VoiceGender.Female, femaleRows),
        new(provider, VoiceGender.Male, maleRows),
    ];

    /// <summary>The female section, drawn on the surface step.</summary>
    public CastingPickSectionViewModel Female => Sections[0];

    /// <summary>The male section, drawn on the zebra step.</summary>
    public CastingPickSectionViewModel Male => Sections[1];
}

/// <summary>
/// One gender section of a provider column: its gender word, its rows in display order, and
/// whether it is the male section, which the view draws on the zebra step. The title keeps the
/// picker's naming rule: the provider label plus the gender word.
/// </summary>
internal sealed class CastingPickSectionViewModel(
    string provider,
    VoiceGender gender,
    IReadOnlyList<CastingRowViewModel> rows)
{
    /// <summary>The section's visible name, "female" or "male".</summary>
    public string GenderWord { get; } = GenderWordOf(gender);

    /// <summary>The user-visible section title: the provider label plus its gender word.</summary>
    public string Title { get; } = $"{VoiceDisplay.ProviderLabel(provider)} {GenderWordOf(gender)}";

    /// <summary>Whether this is the male section, the one the view paints on the zebra step.</summary>
    public bool IsMale { get; } = gender == VoiceGender.Male;

    public IReadOnlyList<CastingRowViewModel> Rows { get; } = rows;

    /// <summary>The section's voice count as one short line, "0 voices" through "n voices".</summary>
    public string CountText => Rows.Count == 1 ? "1 voice" : $"{Rows.Count} voices";

    private static string GenderWordOf(VoiceGender gender) =>
        gender == VoiceGender.Female ? "female" : "male";
}
