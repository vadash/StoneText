using System.ComponentModel;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// One edge-view row. It holds the value the snapshot published for its chapter, which names one
/// chapter of one import, and never a live chapter. It reads inclusion from the live snapshot, so
/// a toggle settles through the workflow's book gate and the row reads as excluded once the book
/// drops its chapter, which is what a row that outlived a cleared or replaced book shows.
/// </summary>
internal sealed class ChapterRowViewModel(ChapterInclusion chapter, BookWorkflow workflow) : INotifyPropertyChanged
{
    public int SpinePosition => chapter.SpinePosition;

    public string Label => $"{chapter.SpinePosition}: {chapter.SourceHref}";

    public bool Included
    {
        get => workflow.ReadSnapshot().Chapters
            .FirstOrDefault(candidate => candidate.Names(chapter.ConversionId, chapter.SpinePosition))
            ?.Included ?? false;
        set
        {
            if (Included == value)
                return;
            workflow.SetChapterIncluded(chapter, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
