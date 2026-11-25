using System.ComponentModel;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// One chapter row: every chapter of the live import gets one, in Calibre order. It holds the value
/// the snapshot published for its chapter, which names one chapter of one import, and never a live
/// chapter. It reads inclusion from the live snapshot, so a toggle settles through the workflow's
/// book gate and the row reads as excluded once the book drops its chapter, which is what a row
/// that outlived a cleared or replaced book shows.
/// </summary>
internal sealed class ChapterRowViewModel(ChapterInclusion chapter, BookWorkflow workflow) : INotifyPropertyChanged
{
    public int SpinePosition => chapter.SpinePosition;

    public string Label => $"{chapter.SpinePosition}: {ChapterLabel}";

    private string ChapterLabel => string.IsNullOrWhiteSpace(chapter.Title)
        ? $"Chapter {chapter.SpinePosition}"
        : chapter.Title;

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
            RepublishIncluded();
        }
    }

    /// <summary>
    /// Republishes <see cref="Included"/> for a row a bulk write moved: the getter already reads
    /// the live snapshot, so the raise is all this row needs to show its chapter's new value.
    /// </summary>
    internal void RepublishIncluded() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));

    public event PropertyChangedEventHandler? PropertyChanged;
}
