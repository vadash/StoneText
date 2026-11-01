using System.Text.Json;

namespace StoneText.App.Persistence;

internal readonly record struct ScreenBounds(double Left, double Top, double Width, double Height);

internal sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);

internal static class WindowPlacementRules
{
    public const double MinimumWidth = 1100;
    public const double MinimumHeight = 700;

    /// <summary>Clamps the saved normal rectangle onto the screen at the minimum size.</summary>
    public static WindowPlacement Clamp(WindowPlacement saved, ScreenBounds screen)
    {
        double width = Math.Min(Math.Max(saved.Width, MinimumWidth), Math.Max(screen.Width, MinimumWidth));
        double height = Math.Min(Math.Max(saved.Height, MinimumHeight), Math.Max(screen.Height, MinimumHeight));
        double rightmostLeft = Math.Max(screen.Left, screen.Left + screen.Width - width);
        double bottommostTop = Math.Max(screen.Top, screen.Top + screen.Height - height);
        return saved with
        {
            Left = Math.Clamp(saved.Left, screen.Left, rightmostLeft),
            Top = Math.Clamp(saved.Top, screen.Top, bottommostTop),
            Width = width,
            Height = height,
        };
    }

    /// <summary>True when the saved normal rectangle lies wholly inside the screen bounds.</summary>
    public static bool NormalRectangleIsOnScreen(WindowPlacement saved, ScreenBounds screen) =>
        saved.Left >= screen.Left
        && saved.Top >= screen.Top
        && saved.Left + saved.Width <= screen.Left + screen.Width
        && saved.Top + saved.Height <= screen.Top + screen.Height;
}

internal sealed class WindowPlacementStore
{
    public const string FileName = "window.json";

    private static readonly JsonSerializerOptions FileFormat = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _path;

    public WindowPlacementStore(string dataRoot) => _path = Path.Combine(dataRoot, FileName);

    /// <summary>Null when the file is absent or unreadable/corrupt; a corrupt file is ignored, never thrown.</summary>
    public WindowPlacement? Load()
    {
        try
        {
            if (!File.Exists(_path))
                return null;
            PlacementFile? file = JsonSerializer.Deserialize<PlacementFile>(File.ReadAllText(_path), FileFormat);
            return file?.ToPlacement();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Atomic write to <DATA>/window.json; a write failure never escapes the close path.</summary>
    public void Save(WindowPlacement placement)
    {
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(PlacementFile.From(placement), FileFormat);
            AtomicFile.WriteAllBytesAtomic(_path, bytes, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The on-disk shape. Every field is nullable so an absent one is distinguishable from a
    /// legitimate zero, and a record that cannot be read back whole is corrupt.
    /// </summary>
    private sealed record PlacementFile(
        double? Left,
        double? Top,
        double? Width,
        double? Height,
        bool? Maximized)
    {
        public static PlacementFile From(WindowPlacement placement) =>
            new(placement.Left, placement.Top, placement.Width, placement.Height, placement.Maximized);

        public WindowPlacement? ToPlacement()
        {
            if (Left is not { } left
                || Top is not { } top
                || Width is not { } width
                || Height is not { } height
                || Maximized is not { } maximized)
            {
                return null;
            }

            if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height))
                return null;
            if (width <= 0 || height <= 0)
                return null;

            return new WindowPlacement(left, top, width, height, maximized);
        }
    }
}
