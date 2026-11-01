using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Workspace;

/// <summary>
/// Window placement contract: the saved normal rectangle round-trips through
/// <c>&lt;DATA&gt;/window.json</c>, a corrupt or missing file is ignored instead of thrown, a
/// restore is clamped onto the virtual screen at 1100 by 700, and a maximized state is restored
/// only while its saved normal rectangle is still wholly on screen.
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
        var saved = new WindowPlacement(-12.5, 34.25, 1280, 800, Maximized: true);

        store.Save(saved);
        WindowPlacement? loaded = StoreAt(dataRoot).Load();

        Assert.Equal(saved, loaded);
        string path = Path.Combine(dataRoot, "window.json");
        Assert.True(File.Exists(path));
        string json = File.ReadAllText(path);
        Assert.Contains("\"left\"", json, StringComparison.Ordinal);
        Assert.Contains("\"maximized\"", json, StringComparison.Ordinal);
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
    public void Load_returns_null_when_a_field_is_missing()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":1100,\"height\":700}");

        Assert.Null(StoreAt(dataRoot).Load());
    }

    [Fact]
    public void Load_returns_null_when_a_dimension_is_not_positive()
    {
        string dataRoot = NewDataRoot();
        File.WriteAllText(
            Path.Combine(dataRoot, "window.json"),
            "{\"left\":10,\"top\":10,\"width\":0,\"height\":700,\"maximized\":false}");

        Assert.Null(StoreAt(dataRoot).Load());
    }

    [Fact]
    public void Clamp_moves_an_off_screen_rectangle_onto_the_screen_at_the_minimum_size()
    {
        var saved = new WindowPlacement(OffScreenLeft, OffScreenTop, 400, 200, Maximized: false);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, LaptopScreen);

        Assert.Equal(0, clamped.Left);
        Assert.Equal(0, clamped.Top);
        Assert.Equal(1100, clamped.Width);
        Assert.Equal(700, clamped.Height);
        Assert.False(clamped.Maximized);
    }

    [Fact]
    public void Clamp_grows_a_below_minimum_on_screen_window_and_keeps_it_on_screen()
    {
        var saved = new WindowPlacement(100, 100, 800, 500, Maximized: false);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, LaptopScreen);

        Assert.Equal(100, clamped.Left);
        Assert.Equal(100, clamped.Top);
        Assert.Equal(1100, clamped.Width);
        Assert.Equal(700, clamped.Height);
        Assert.True(WindowPlacementRules.NormalRectangleIsOnScreen(clamped, LaptopScreen));
    }

    [Fact]
    public void Clamp_caps_a_window_larger_than_the_screen_to_the_screen()
    {
        var saved = new WindowPlacement(0, 0, 3000, 2000, Maximized: true);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, LaptopScreen);

        Assert.Equal(0, clamped.Left);
        Assert.Equal(0, clamped.Top);
        Assert.Equal(1920, clamped.Width);
        Assert.Equal(1080, clamped.Height);
        Assert.True(clamped.Maximized);
    }

    [Fact]
    public void Clamp_uses_the_minimum_size_when_the_screen_is_smaller_than_it()
    {
        var screen = new ScreenBounds(0, 0, 800, 500);
        var saved = new WindowPlacement(40, 40, 300, 200, Maximized: false);

        WindowPlacement clamped = WindowPlacementRules.Clamp(saved, screen);

        Assert.Equal(1100, clamped.Width);
        Assert.Equal(700, clamped.Height);
        Assert.Equal(0, clamped.Left);
        Assert.Equal(0, clamped.Top);
    }

    [Fact]
    public void Normal_rectangle_is_on_screen_only_when_it_lies_wholly_inside_the_screen()
    {
        var inside = new WindowPlacement(100, 100, 1100, 700, Maximized: false);
        var hangingRight = new WindowPlacement(1000, 100, 1100, 700, Maximized: false);
        var hangingBelow = new WindowPlacement(100, 700, 1100, 700, Maximized: false);

        Assert.True(WindowPlacementRules.NormalRectangleIsOnScreen(inside, LaptopScreen));
        Assert.False(WindowPlacementRules.NormalRectangleIsOnScreen(hangingRight, LaptopScreen));
        Assert.False(WindowPlacementRules.NormalRectangleIsOnScreen(hangingBelow, LaptopScreen));
    }

    [Fact]
    public void Maximized_flag_does_not_change_whether_the_normal_rectangle_is_on_screen()
    {
        var minimized = new WindowPlacement(100, 100, 1100, 700, Maximized: false);
        var maximized = minimized with { Maximized = true };

        Assert.Equal(
            WindowPlacementRules.NormalRectangleIsOnScreen(minimized, LaptopScreen),
            WindowPlacementRules.NormalRectangleIsOnScreen(maximized, LaptopScreen));
    }
}
