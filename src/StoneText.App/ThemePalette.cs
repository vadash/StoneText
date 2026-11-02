using System.Windows;
using StoneText.App.Persistence;

namespace StoneText.App;

/// <summary>
/// Applies the app-owned colour palette for one theme. Every consumer reads the palette through a
/// <c>DynamicResource</c> lookup, so replacing the dictionary updates a live window on a toggle;
/// the dictionary is inserted at the front of the merged list, which keeps later dictionaries the
/// ones that win a duplicate key.
/// </summary>
internal static class ThemePalette
{
    private static ResourceDictionary? _applied;

    /// <summary>
    /// Swaps in the palette for <paramref name="theme"/>. Safe before the first window loads, and
    /// safe to repeat: the dictionary applied last time is removed before the new one is added.
    /// </summary>
    public static void Apply(AppTheme theme)
    {
        ResourceDictionary palette = new() { Source = PaletteUri(theme) };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_applied is not null)
        {
            merged.Remove(_applied);
        }

        merged.Insert(0, palette);
        _applied = palette;
    }

    private static Uri PaletteUri(AppTheme theme)
    {
        string mode = theme == AppTheme.Light ? "Light" : "Dark";
        string assembly = typeof(ThemePalette).Assembly.GetName().Name!;
        return new Uri($"pack://application:,,,/{assembly};component/Themes/Theme.{mode}.xaml", UriKind.Absolute);
    }
}
