using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using StoneText.App.ViewModels;

namespace StoneText.App;

/// <summary>
/// Code-behind for the shared casting resources, carrying the one rule markup cannot express.
/// The picker's select box mirrors the active role's current choice one way, so the box itself
/// never invents an assignment; taking the voice runs from the box's checked state rather than
/// from its command, because a command runs only on a click and the automation toggle pattern
/// flips a check box without raising one. A click ends in the same state change, so one hook
/// covers both. Afterwards the box re-reads the view model, because a selection the workflow
/// refuses must not leave a tick the cast never took.
/// </summary>
public partial class CastingStyles : ResourceDictionary
{
    private void OnPickerRowChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: CastingRowViewModel row } box)
            return;

        // A tick the view model already reports was pushed down by it, not asked for here.
        if (!row.IsCurrentChoice && row.SelectCommand.CanExecute(null))
            row.SelectCommand.Execute(null);

        // Deferred so the view model's own answer is in place: an assignment that was taken or
        // refused has published by then, and this corrects the box either way.
        box.Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => Resync(box)));
    }

    private void OnPickerRowUnchecked(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: CastingRowViewModel row } box)
            return;

        // Clearing a tick the view model asked for is the ordinary case. A clear that arrives
        // while the role still holds this voice asks for nothing, because clearing never releases
        // a voice, so the tick goes back where the view model says it belongs.
        if (row.IsCurrentChoice)
            Resync(box);
    }

    /// <summary>
    /// Pulls the view model's answer into the box after a toggle it did not ask for. The toggle
    /// writes through SetCurrentValue, which keeps the one-way binding, so this stays live.
    /// </summary>
    private static void Resync(CheckBox box) =>
        BindingOperations.GetBindingExpression(box, ToggleButton.IsCheckedProperty)?.UpdateTarget();
}
