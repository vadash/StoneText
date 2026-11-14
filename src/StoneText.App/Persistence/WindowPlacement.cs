using System.Text.Json;

namespace StoneText.App.Persistence;

internal readonly record struct ScreenBounds(double Left, double Top, double Width, double Height);

internal sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);

internal enum AppTheme
{
    Dark,
    Light,
}

internal sealed record SavedWindowState(WindowPlacement? Placement, AppTheme ThemeMode)
{
    /// <summary>The dock's persisted open state and height; defaults to open at 200.</summary>
    public ActivityDockState Activity { get; init; } = ActivityDockState.Default;
}

/// <summary>
/// The Activity dock's persisted state: whether the dock shows its rows and its expanded
/// height. Both fields have session-safe defaults, so a missing or invalid field loads open
/// at 200 rather than collapsing the dock.
/// </summary>
internal sealed record ActivityDockState(bool IsOpen, double Height)
{
    /// <summary>The dock's default expanded height.</summary>
    public const double DefaultHeight = 200;

    /// <summary>Open at the default height: what an absent dock section reads as.</summary>
    public static ActivityDockState Default { get; } = new(IsOpen: true, Height: DefaultHeight);
}

/// <summary>
/// Clamps a saved dock height into [120, 45% of the window height]. The lower bound keeps the
/// header and one row visible; the share keeps the dock from eating the work area.
/// </summary>
internal static class ActivityDockRules
{
    /// <summary>The smallest expanded height that still shows the header and one row.</summary>
    public const double MinimumHeight = 120;

    /// <summary>The largest share of the window height the dock may take.</summary>
    public const double MaximumShare = 0.45;

    /// <summary>Clamps the saved height; a non-finite height reads as the default.</summary>
    public static double ClampHeight(double height, double windowHeight)
    {
        if (!double.IsFinite(height))
            return ActivityDockState.DefaultHeight;
        double ceiling = double.IsFinite(windowHeight)
            ? Math.Max(MinimumHeight, windowHeight * MaximumShare)
            : MinimumHeight;
        return Math.Clamp(height, MinimumHeight, ceiling);
    }
}

internal static class WindowPlacementRules
{
    public const double MinimumWidth = 1140;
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

    /// <summary>
    /// Null only when the file is absent or unreadable/corrupt; a corrupt file is ignored, never
    /// thrown. A readable file always has a theme, and its placement is null when any placement
    /// field is missing or invalid.
    /// </summary>
    public SavedWindowState? Load()
    {
        try
        {
            if (!File.Exists(_path))
                return null;
            PlacementFile? file = JsonSerializer.Deserialize<PlacementFile>(File.ReadAllText(_path), FileFormat);
            return file is null ? null : new SavedWindowState(file.ToPlacement(), file.ToTheme()) { Activity = file.ToActivity() };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Atomic write to <DATA>/window.json; a write failure never escapes the close path.</summary>
    public void Save(SavedWindowState state)
    {
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(PlacementFile.From(state), FileFormat);
            AtomicFile.WriteAllBytesAtomic(_path, bytes, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The on-disk shape. Every field is nullable so an absent one is distinguishable from a
    /// legitimate zero, and a placement that cannot be read back whole leaves its fields null.
    /// </summary>
    private sealed record PlacementFile(
        double? Left,
        double? Top,
        double? Width,
        double? Height,
        bool? Maximized,
        string? ThemeMode,
        bool? ActivityOpen,
        double? ActivityHeight)
    {
        public static PlacementFile From(SavedWindowState state) =>
            state.Placement is { } placement
                ? new(
                    placement.Left,
                    placement.Top,
                    placement.Width,
                    placement.Height,
                    placement.Maximized,
                    ThemeText(state.ThemeMode),
                    state.Activity.IsOpen,
                    state.Activity.Height)
                : new(null, null, null, null, null, ThemeText(state.ThemeMode), state.Activity.IsOpen, state.Activity.Height);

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

        /// <summary>
        /// Reads the dock's persisted state field by field: an absent flag stays open, and a
        /// missing or non-positive height reads as the default. The view clamps the height
        /// against its window after this load.
        /// </summary>
        public ActivityDockState ToActivity() => new(
            IsOpen: ActivityOpen ?? true,
            Height: ActivityHeight is { } height && double.IsFinite(height) && height > 0
                ? height
                : ActivityDockState.DefaultHeight);

        public AppTheme ToTheme() =>
            string.Equals(ThemeMode, "light", StringComparison.OrdinalIgnoreCase) ? AppTheme.Light : AppTheme.Dark;

        private static string ThemeText(AppTheme theme) => theme == AppTheme.Light ? "light" : "dark";
    }
}
