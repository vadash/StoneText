using System.Windows.Media;

namespace StoneText.App.ViewModels;

/// <summary>
/// One provider-and-gender column of the voice picker: its title, its rows in display order, and
/// the ground the whole column sits on. The ground is a brush rather than a flag or a colour
/// name because the view must show the provider without reading text, and a brush is the one
/// shape a binding can use directly. Columns are rebuilt as a whole, so the rows are a fixed list.
/// </summary>
internal sealed class CastingPickColumnViewModel(
    string title,
    bool isEdge,
    IReadOnlyList<CastingRowViewModel> rows,
    string? unavailableReason)
{
    // Light blue for Edge and light green for Phonon; both frozen, because one column instance is
    // published to the view from whichever thread rebuilt the picker and a frozen brush is safe
    // to read from any of them.
    private static readonly Brush EdgeGround = FrozenGround(0xEA, 0xF3, 0xFB);

    private static readonly Brush PhononGround = FrozenGround(0xE9, 0xF5, 0xEA);

    public string Title { get; } = title;

    public bool IsEdge { get; } = isEdge;

    /// <summary>The column's ground: light blue for Edge, light green for Phonon.</summary>
    public Brush Ground { get; } = isEdge ? EdgeGround : PhononGround;

    public IReadOnlyList<CastingRowViewModel> Rows { get; } = rows;

    /// <summary>
    /// The provider's own declared reason it cannot run, or null when it can. The column shows
    /// this above its empty row list, so the provider's declaration is the one availability
    /// answer and the screen never computes a rule of its own.
    /// </summary>
    public string? UnavailableReason { get; } = unavailableReason;

    private static SolidColorBrush FrozenGround(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
