using System.Windows.Media;
using StoneText.App.Edge;
using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>
/// One provider-and-gender column of the voice picker: its title, the provider and gender it
/// offers, its rows in display order, and the ground the whole column sits on. The ground is a
/// colour rather than a flag because the view must show the provider without reading text, and a
/// brush is the one shape a binding can use directly. Columns are rebuilt as a whole, so the rows
/// are a fixed list.
/// </summary>
internal sealed class CastingPickColumnViewModel(
    string provider,
    VoiceGender gender,
    IReadOnlyList<CastingRowViewModel> rows)
{
    // Light blue for Edge and light green for every other provider; both frozen, because one
    // column instance is published to the view from whichever thread rebuilt the picker and a
    // frozen brush is safe to read from any of them.
    private static readonly Brush EdgeGround = FrozenGround(0xEA, 0xF3, 0xFB);

    private static readonly Brush OtherGround = FrozenGround(0xE9, 0xF5, 0xEA);

    /// <summary>The user-visible column name: the provider id title-cased plus its gender.</summary>
    public string Title { get; } = $"{char.ToUpperInvariant(provider[0])}{provider[1..]} {GenderWord(gender)}";

    public string Provider { get; } = provider;

    public VoiceGender Gender { get; } = gender;

    /// <summary>The column's ground: light blue for Edge, light green for every other provider.</summary>
    public Brush Ground { get; } = provider == EdgeProvider.ProviderId ? EdgeGround : OtherGround;

    public IReadOnlyList<CastingRowViewModel> Rows { get; } = rows;

    private static string GenderWord(VoiceGender gender) =>
        gender == VoiceGender.Female ? "female" : "male";

    private static SolidColorBrush FrozenGround(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
