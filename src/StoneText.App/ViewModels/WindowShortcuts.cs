using System.Windows.Input;

namespace StoneText.App.ViewModels;

/// <summary>
/// One keyboard action the window binds. Carry-over and Voice have no member, so neither screen
/// can gain a shortcut by naming one.
/// </summary>
internal enum ShortcutAction
{
    ShowBook,
    ShowReview,
    ShowCasting,
    ShowConversion,
    ShowSettings,
    Import,
    PrimaryAction,
    ToggleActivity,
    DismissStagedBar,
}

/// <summary>
/// One window gesture: the key, the modifiers it requires, and the action it runs. A gesture
/// carries modifiers here so a bare digit or a plain letter never steals a key from a text field.
/// </summary>
internal readonly record struct WindowShortcut(Key Key, ModifierKeys Modifiers, ShortcutAction Action);

/// <summary>
/// The window's keyboard surface as data, so the window binds exactly this table and the tests
/// name every gesture without a window. <see cref="CommandFor"/> routes one action to the command
/// the view model already exposes, which keeps one command per behavior.
/// </summary>
internal static class WindowShortcuts
{
    internal static IReadOnlyList<WindowShortcut> All { get; } =
    [
        new(Key.D1, ModifierKeys.Control, ShortcutAction.ShowBook),
        new(Key.D2, ModifierKeys.Control, ShortcutAction.ShowReview),
        new(Key.D3, ModifierKeys.Control, ShortcutAction.ShowCasting),
        new(Key.D4, ModifierKeys.Control, ShortcutAction.ShowConversion),
        new(Key.OemComma, ModifierKeys.Control, ShortcutAction.ShowSettings),
        new(Key.O, ModifierKeys.Control, ShortcutAction.Import),
        new(Key.Enter, ModifierKeys.Control, ShortcutAction.PrimaryAction),
        new(Key.Oem3, ModifierKeys.Control, ShortcutAction.ToggleActivity),
        new(Key.Escape, ModifierKeys.None, ShortcutAction.DismissStagedBar),
    ];

    /// <summary>
    /// The command one gesture runs. The table has no action for Carry-over or Voice, so this
    /// method has nothing to route for them.
    /// </summary>
    internal static ICommand CommandFor(MainWindowViewModel model, ShortcutAction action) => action switch
    {
        ShortcutAction.ShowBook => model.ShowBookCommand,
        ShortcutAction.ShowReview => model.ShowReviewCommand,
        ShortcutAction.ShowCasting => model.ShowCastingCommand,
        ShortcutAction.ShowConversion => model.ShowConversionCommand,
        ShortcutAction.ShowSettings => model.ShowSettingsCommand,
        ShortcutAction.Import => model.ImportCommand,
        ShortcutAction.PrimaryAction => model.PrimaryActionCommand,
        ShortcutAction.ToggleActivity => model.Activity.ToggleExpandedCommand,
        ShortcutAction.DismissStagedBar => model.DismissStagedBarCommand,
        _ => throw new ArgumentOutOfRangeException(
            nameof(action), action, "No command is wired for this shortcut."),
    };
}
