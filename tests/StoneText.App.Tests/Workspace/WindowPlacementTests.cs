using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Workspace;

/// <summary>
/// Window state contract: the saved normal rectangle and theme mode round-trip through
/// <c>&lt;DATA&gt;/window.json</c>, a corrupt or missing file is ignored instead of thrown, a
/// restore is clamped onto the virtual screen at 1140 by 700, and a maximized state is restored
/// only while its saved normal rectangle is still wholly on screen. The placement and the theme
/// are independent: a missing or invalid placement keeps the theme, and an unknown theme reads
/// as Dark.
/// </summary>
public sealed class WindowPlacementTests
{
    private const double OffScreenLeft = -5000;
    private const double OffScreenTop = -5000;

    private static readonly ScreenBounds LaptopScreen = new(0, 0, 1920, 1080);

    private static string NewDataRoot() => WorkPaths.NewCaseDirectory("window-placement");

    private static WindowPlacementStore StoreAt(string dataRoot) => new(dataRoot);

    [Fact]
    public void Save_then_load_round_trips_all_five_fields_through_window_json()
    {
        string dataRoot = NewDataRoot();
        WindowPlacementStore store = StoreAt(dataRoot);
        var placement = new WindowPlacement(-12.5, 34.25, 1280, 800, Maximized: true);

        store.Save(new SavedWindowState(placement, AppTheme.Dark));
        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Equal(placement, loaded.Placement);
        Assert.Equal(AppTheme.Dark, loaded.ThemeMode);
        string path = Path.Combine(dataRoot, "window.json");
        Assert.True(File.Exists(path));
        string json = File.ReadAllText(path);
        Assert.Contains("\"left\"", json, StringComparison.Ordinal);
        Assert.Contains("\"maximized\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_reads_a_saved_light_theme_with_its_placement()
    {
        string dataRoot = NewDataRoot();
        var placement = new WindowPlacement(100, 200, 1280, 800, Maximized: false);

        StoreAt(dataRoot).Save(new SavedWindowState(placement, AppTheme.Light));
        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Equal(placement, loaded.Placement);
        Assert.Equal(AppTheme.Light, loaded.ThemeMode);
    }

    [Fact]
    public void Load_returns_null_when_window_json_is_absent()
    {
        string dataRoot = NewDataRoot();

        Assert.Null(StoreAt(dataRoot).Load());
    }

    [Fact]
    public void Load_returns_null_for_unparseable_window_json()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(Path.Combine(dataRoot, "window.json"), "{ this is not json");

        Assert.Null(StoreAt(dataRoot).Load());
    }

    [Fact]
    public void Load_keeps_placement_null_and_reads_dark_when_a_placement_field_is_missing()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":1100,\"height\":700}");

        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Null(loaded.Placement);
        Assert.Equal(AppTheme.Dark, loaded.ThemeMode);
    }

    [Fact]
    public void Load_keeps_placement_null_and_keeps_the_theme_when_a_dimension_is_not_positive()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":0,\"height\":700,\"maximized\":false,\"themeMode\":\"light\"}");

        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Null(loaded.Placement);
        Assert.Equal(AppTheme.Light, loaded.ThemeMode);
    }

    [Fact]
    public void Load_keeps_the_placement_and_reads_dark_when_theme_mode_is_missing()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":1100,\"height\":700,\"maximized\":false}");

        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Equal(new WindowPlacement(10, 10, 1100, 700, Maximized: false), loaded.Placement);
        Assert.Equal(AppTheme.Dark, loaded.ThemeMode);
    }

    [Fact]
    public void Load_keeps_the_placement_and_reads_dark_when_theme_mode_is_unknown()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":1100,\"height\":700,\"maximized\":true,\"themeMode\":\"sepia\"}");

        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Equal(new WindowPlacement(10, 10, 1100, 700, Maximized: true), loaded.Placement);
        Assert.Equal(AppTheme.Dark, loaded.ThemeMode);
    }

    [Fact]
    public void Load_reads_light_with_no_placement_when_only_theme_mode_is_written()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(Path.Combine(dataRoot, "window.json"), "{\"themeMode\":\"light\"}");

        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Null(loaded.Placement);
        Assert.Equal(AppTheme.Light, loaded.ThemeMode);
    }

    [Fact]
    public void Save_writes_the_theme_mode_as_dark_or_light()
    {
        string dataRoot = NewDataRoot();
        WindowPlacementStore store = StoreAt(dataRoot);
        string path = Path.Combine(dataRoot, "window.json");

        store.Save(new SavedWindowState(null, AppTheme.Light));
        Assert.Contains("\"themeMode\":\"light\"", File.ReadAllText(path), StringComparison.Ordinal);

        store.Save(new SavedWindowState(null, AppTheme.Dark));
        Assert.Contains("\"themeMode\":\"dark\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Clamp_moves_an_off_screen_rectangle_onto_the_screen_at_the_minimum_size()
    {
        var saved = new WindowPlacement(OffScreenLeft, OffScreenTop, 1280, 800, Maximized: false);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, LaptopScreen);

        Assert.Equal(0, clamped.Left);
        Assert.Equal(0, clamped.Top);
        Assert.Equal(1280, clamped.Width);
        Assert.Equal(800, clamped.Height);
        Assert.True(WindowPlacementRules.NormalRectangleIsOnScreen(clamped, LaptopScreen));
    }

    [Fact]
    public void Clamp_grows_a_below_minimum_on_screen_window_and_keeps_it_on_screen()
    {
        var saved = new WindowPlacement(100, 100, 400, 300, Maximized: false);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, LaptopScreen);

        Assert.Equal(WindowPlacementRules.MinimumWidth, clamped.Width);
        Assert.Equal(WindowPlacementRules.MinimumHeight, clamped.Height);
        Assert.True(WindowPlacementRules.NormalRectangleIsOnScreen(clamped, LaptopScreen));
    }

    [Fact]
    public void Clamp_caps_a_window_larger_than_the_screen_to_the_screen()
    {
        var saved = new WindowPlacement(0, 0, 4000, 3000, Maximized: false);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, LaptopScreen);

        Assert.Equal(1920, clamped.Width);
        Assert.Equal(1080, clamped.Height);
        Assert.True(WindowPlacementRules.NormalRectangleIsOnScreen(clamped, LaptopScreen));
    }

    [Fact]
    public void Clamp_uses_the_minimum_size_when_the_screen_is_smaller_than_it()
    {
        var tinyScreen = new ScreenBounds(0, 0, 800, 600);
        var saved = new WindowPlacement(0, 0, 1280, 800, Maximized: false);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, tinyScreen);

        Assert.Equal(WindowPlacementRules.MinimumWidth, clamped.Width);
        Assert.Equal(WindowPlacementRules.MinimumHeight, clamped.Height);
    }

    [Fact]
    public void Normal_rectangle_is_on_screen_only_when_it_lies_wholly_inside_the_screen()
    {
        var inside = new WindowPlacement(100, 100, 1280, 800, Maximized: false);
        var straddling = new WindowPlacement(1200, 100, 1280, 800, Maximized: false);

        Assert.True(WindowPlacementRules.NormalRectangleIsOnScreen(inside, LaptopScreen));
        Assert.False(WindowPlacementRules.NormalRectangleIsOnScreen(straddling, LaptopScreen));
    }

    [Fact]
    public void Maximized_flag_does_not_change_whether_the_normal_rectangle_is_on_screen()
    {
        var normal = new WindowPlacement(100, 100, 1280, 800, Maximized: false);
        var maximized = normal with { Maximized = true };

        Assert.Equal(
            WindowPlacementRules.NormalRectangleIsOnScreen(normal, LaptopScreen),
            WindowPlacementRules.NormalRectangleIsOnScreen(maximized, LaptopScreen));
    }

    [Fact]
    public void Save_then_load_round_trips_the_activity_dock_state()
    {
        string dataRoot = NewDataRoot();
        var state = new SavedWindowState(
            new WindowPlacement(100, 200, 1280, 800, Maximized: false),
            AppTheme.Light)
        {
            Activity = new ActivityDockState(IsOpen: false, Height: 240),
        };

        StoreAt(dataRoot).Save(state);
        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Equal(new ActivityDockState(IsOpen: false, Height: 240), loaded.Activity);
        string json = File.ReadAllText(Path.Combine(dataRoot, "window.json"));
        Assert.Contains("\"activityOpen\"", json, StringComparison.Ordinal);
        Assert.Contains("\"activityHeight\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_reads_the_default_dock_when_the_activity_fields_are_absent()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":1100,\"height\":700,\"maximized\":false,\"themeMode\":\"light\"}");

        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.Equal(ActivityDockState.Default, loaded.Activity);
        Assert.True(loaded.Activity.IsOpen);
    }

    [Fact]
    public void Load_reads_the_default_height_when_the_saved_height_is_not_positive()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":1100,\"height\":700,\"maximized\":false,\"themeMode\":\"light\",\"activityOpen\":false,\"activityHeight\":0}");

        SavedWindowState? loaded = StoreAt(dataRoot).Load();

        Assert.NotNull(loaded);
        Assert.False(loaded.Activity.IsOpen);
        Assert.Equal(ActivityDockState.DefaultHeight, loaded.Activity.Height);
    }

    [Theory]
    [InlineData(60, 800, 120)]
    [InlineData(500, 800, 360)]
    [InlineData(200, 1080, 200)]
    [InlineData(90, 200, 120)]
    public void Dock_height_clamps_to_the_open_minimum_and_its_share_of_the_window(
        double saved, double windowHeight, double expected)
    {
        Assert.Equal(expected, ActivityDockRules.ClampHeight(saved, windowHeight));
    }

    [Fact]
    public void Dock_height_clamp_reads_the_default_for_a_nonfinite_height()
    {
        Assert.Equal(ActivityDockState.DefaultHeight, ActivityDockRules.ClampHeight(double.NaN, 800));
    }
}
