using System.Windows;
using System.Windows.Input;

namespace StoneText.App.Controls;

/// <summary>
/// Tracks where a window's last input came from, so chrome that would otherwise draw a focus
/// ring on every focus can draw it only for keyboard-arrived focus. One attached flag, updated
/// by the window's tunneling mouse and key handlers before the target control takes focus; a
/// style gates its ring on that flag together with the element's own focus state. Run
/// <see cref="Track"/> once from the window's constructor.
/// </summary>
public static class FocusModality
{
    /// <summary>True after the last input in the window came from the keyboard, false after a mouse press.</summary>
    public static readonly DependencyProperty IsKeyboardFocusProperty =
        DependencyProperty.RegisterAttached(
            "IsKeyboardFocus",
            typeof(bool),
            typeof(FocusModality),
            new FrameworkPropertyMetadata(false));

    public static bool GetIsKeyboardFocus(DependencyObject element) =>
        (bool)element.GetValue(IsKeyboardFocusProperty);

    public static void SetIsKeyboardFocus(DependencyObject element, bool value) =>
        element.SetValue(IsKeyboardFocusProperty, value);

    /// <summary>Marks the window's input modality, so its descendants' ring bindings follow it.</summary>
    public static void Track(Window window)
    {
        window.PreviewMouseDown += (_, _) => window.SetValue(IsKeyboardFocusProperty, false);
        window.PreviewKeyDown += (_, _) => window.SetValue(IsKeyboardFocusProperty, true);
    }
}
