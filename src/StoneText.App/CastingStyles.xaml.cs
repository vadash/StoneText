using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using StoneText.App.ViewModels;

namespace StoneText.App;

/// <summary>
/// Code-behind for the shared casting resources. The picker's rules live in the view model and its
/// command gates, so the handler here only turns keys into focus moves and command calls; the class
/// also exists because x:Class requires one beside the markup.
/// </summary>
public partial class CastingStyles : ResourceDictionary
{
    private const string SelectAutomationId = "CastingRowSelect";

    private sealed class VoiceRowWatch
    {
        public CastingRowViewModel? Row { get; init; }

        public PropertyChangedEventHandler? Handler { get; init; }
    }

    private static readonly ConditionalWeakTable<FrameworkElement, VoiceRowWatch> VoiceRowWatches = new();

    /// <summary>
    /// Scrolls a picker row into view when the active role's own choice lands on it. The role
    /// list sets that flag on the row holding the role's voice, so clicking a role lands the
    /// picker on the cell that holds it even when the cell sits below the column's first
    /// screenful. The move is deferred because the flag can change while the row is measured.
    /// </summary>
    private void OnVoicePickerRowLoaded(object sender, RoutedEventArgs e) =>
        WatchVoiceRow(sender as FrameworkElement);

    private void OnVoicePickerRowUnloaded(object sender, RoutedEventArgs e) =>
        UnwatchVoiceRow(sender as FrameworkElement);

    private void OnVoicePickerRowDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        WatchVoiceRow(sender as FrameworkElement);

    private static void WatchVoiceRow(FrameworkElement? row)
    {
        if (row is null)
            return;
        UnwatchVoiceRow(row);
        if (row.DataContext is not CastingRowViewModel model)
            return;
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(CastingRowViewModel.IsCurrentChoice) && model.IsCurrentChoice)
                BringVoiceRowIntoView(row);
        };
        model.PropertyChanged += handler;
        VoiceRowWatches.Add(row, new VoiceRowWatch { Row = model, Handler = handler });
        if (model.IsCurrentChoice)
            BringVoiceRowIntoView(row);
    }

    private static void UnwatchVoiceRow(FrameworkElement? row)
    {
        if (row is null || !VoiceRowWatches.TryGetValue(row, out VoiceRowWatch? watch))
            return;
        VoiceRowWatches.Remove(row);
        if (watch.Row is { } model && watch.Handler is { } handler)
            model.PropertyChanged -= handler;
    }

    private static void BringVoiceRowIntoView(FrameworkElement row) =>
        row.Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => row.BringIntoView()));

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
