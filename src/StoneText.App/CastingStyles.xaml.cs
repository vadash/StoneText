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
    /// the column owns those keys for every row.
    /// </summary>
    private void OnPickerColumnPreviewKeyDown(object sender, KeyEventArgs e)
    {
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
            case Key.Enter:
                ExecuteIfAllowed(row.SelectCommand);
                e.Handled = true;
                break;
            case Key.Space:
                ExecuteIfAllowed(row.PlayCommand);
                e.Handled = true;
                break;
        }
    }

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
