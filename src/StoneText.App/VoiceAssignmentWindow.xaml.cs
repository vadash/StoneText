using System.Windows;
using StoneText.App.ViewModels;

namespace StoneText.App;

/// <summary>
/// The modeless character assignment window. It binds the same <see cref="CastingViewModel"/> as
/// the main window, so the modal list and the four-column picker show live state rather than a
/// copy. MainWindow owns its lifetime: one instance, shown while the view model's modal flag is
/// open, and closed when the flag closes or the main window closes.
/// </summary>
internal partial class VoiceAssignmentWindow : Window
{
    public VoiceAssignmentWindow(CastingViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }
}
