using System.Windows;
using Microsoft.Win32;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;

namespace StoneText.App;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _model;

    public MainWindow(BookWorkflow workflow)
    {
        InitializeComponent();
        _model = new MainWindowViewModel(workflow, action => Dispatcher.Invoke(action));
        _model.PickEpubPath = PickEpubPath;
        _model.ImportFailed += message =>
            MessageBox.Show(this, message, "StoneText", MessageBoxButton.OK, MessageBoxImage.Error);
        DataContext = _model;
    }

    private string? PickEpubPath()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import EPUB",
            Filter = "EPUB books (*.epub)|*.epub|All files (*.*)|*.*",
            // Start in the directory the app was launched from, not the shell's per-executable
            // last-visited folder, so the picker is predictable when StoneText is started from
            // a book folder.
            InitialDirectory = Environment.CurrentDirectory,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
