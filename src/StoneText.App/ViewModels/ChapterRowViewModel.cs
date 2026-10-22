using System.ComponentModel;
using StoneText.App.BookProcessing;

namespace StoneText.App.ViewModels;

/// <summary>One edge-view row; the checkbox writes straight through to the workflow chapter state.</summary>
internal sealed class ChapterRowViewModel(Chapter chapter) : INotifyPropertyChanged
{
    public Chapter Chapter { get; } = chapter;

    public string Label => $"{Chapter.SpinePosition}: {Chapter.SourceHref}";

    public bool Included
    {
        get => Chapter.Included;
        set
        {
            if (Chapter.Included == value)
                return;
            Chapter.Included = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
