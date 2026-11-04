using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StoneText.App.ViewModels;

namespace StoneText.App;

/// <summary>
/// Code-behind for the shared casting resources. The picker's rules live in the view model and its
/// command gates, and a role change restates marks without moving the table, so the handler here
/// only turns keys into focus moves and command calls; the class also exists because x:Class
/// requires one beside the markup.
/// </summary>
public partial class CastingStyles : ResourceDictionary
{
    private const string SelectAutomationId = "CastingRowSelect";

    /// <summary>
    /// Keyboard operation of one picker column: the arrows move focus between its rows, Enter takes
    /// the focused row's voice, and Space starts or stops its preview. The event previews at the
    /// column because the focused control is a Button, which would act on Enter and Space first;
    /// the column owns those keys for the name control. The note editor and the row's other
    /// controls own Enter and Space themselves, because a hold must start on the hold control and
    /// Space must type in the note box.
    /// </summary>
    private void OnPickerColumnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // The note editor owns every key it uses: Space types a space, Enter saves, and the
        // arrows move the caret. The column must not turn them into a preview, a take, or a
        // focus move while the box holds focus.
        if (Keyboard.FocusedElement is TextBox)
            return;
        if (sender is not ItemsControl column || FindRow(e.OriginalSource as DependencyObject, column) is not { } row)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Up:
            case Key.Down:
                MoveRowFocus(column, row, e.Key == Key.Up ? -1 : 1);
                e.Handled = true;
                break;
            case Key.Enter when !FocusedControlActsOnItsOwn():
                ExecuteIfAllowed(row.SelectCommand);
                e.Handled = true;
                break;
            case Key.Space when !FocusedControlActsOnItsOwn():
                ExecuteIfAllowed(row.PlayCommand);
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// True when the focused control handles Enter and Space itself: the hold control, the Play
    /// button, and the note button. Only the row's name control leaves those keys to the column,
    /// which is how Space previews from the name.
    /// </summary>
    private static bool FocusedControlActsOnItsOwn() =>
        Keyboard.FocusedElement is Button button
        && AutomationProperties.GetAutomationId(button) != SelectAutomationId;

    /// <summary>
    /// Moves focus to the select control of the nearest row the keyboard can reach in the arrow's
    /// direction. Rows whose select control is disabled are skipped, because focus cannot land on
    /// them and the arrow key would otherwise stall there. The search stops at the column's ends,
    /// so the arrow key is consumed even when no enabled control lies ahead and focus never leaves
    /// the column. Focus lands on the select control because that is the row's assign control,
    /// which is what Enter uses.
    /// </summary>
    private static void MoveRowFocus(ItemsControl column, CastingRowViewModel row, int step)
    {
        int index = column.Items.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        for (int targetIndex = index + step; targetIndex >= 0 && targetIndex < column.Items.Count; targetIndex += step)
        {
            if (column.ItemContainerGenerator.ContainerFromIndex(targetIndex) is not { } container
                || FindSelectButton(container) is not { IsEnabled: true } button)
            {
                continue;
            }

            button.Focus();
            button.BringIntoView();
            return;
        }
    }

    /// <summary>
    /// Focuses the one inline note editor when it appears, with its text selected, so a keyboard
    /// user reaches it without a second click. Visibility, not Loaded, is the trigger because the
    /// box lives in the row from the start and only toggles.
    /// </summary>
    private void OnNoteEditorIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || e.NewValue is not true)
            return;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>Enter saves the note and Esc cancels it; both close the editor.</summary>
    private void OnNoteEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not CastingRowViewModel row)
            return;
        if (e.Key == Key.Enter)
        {
            ExecuteIfAllowed(row.CommitNoteCommand);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ExecuteIfAllowed(row.CancelNoteCommand);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Lost focus saves, so moving to another control never loses the edit. A commit that already
    /// closed the editor leaves nothing to do, and the row's own guard stops a re-entrant commit
    /// while a save rebuilds the picker.
    /// </summary>
    private void OnNoteEditorLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box && box.DataContext is CastingRowViewModel row && row.IsEditingNote)
            ExecuteIfAllowed(row.CommitNoteCommand);
    }

    /// <summary>
    /// Runs a row command only when its own gate allows it. The row may be held by another role or
    /// sit in a provider that cannot run, and CanExecute is the one place that decision lives.
    /// </summary>
    private static void ExecuteIfAllowed(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    /// <summary>
    /// The picker row that owns the key, found by walking up from the event source to the column.
    /// The walk stops at the column, so a row of a neighbouring column never matches.
    /// </summary>
    private static CastingRowViewModel? FindRow(DependencyObject? source, ItemsControl column)
    {
        for (var node = source; node is not null && !ReferenceEquals(node, column); node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { DataContext: CastingRowViewModel row })
            {
                return row;
            }
        }

        return null;
    }

    /// <summary>
    /// The row's select control, found through the visual tree by its automation id, because it is
    /// the one part of the row that carries an identity the keyboard can address.
    /// </summary>
    private static Button? FindSelectButton(DependencyObject container)
    {
        if (container is Button button && AutomationProperties.GetAutomationId(button) == SelectAutomationId)
        {
            return button;
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(container); i++)
        {
            if (FindSelectButton(VisualTreeHelper.GetChild(container, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
