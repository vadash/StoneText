using System.ComponentModel;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// One edge-view row. It holds the values the snapshot published and settles a toggle through the
/// workflow's book gate, then rebinds from the snapshot that write returns, so it can never show a
/// chapter the book no longer holds.
/// </summary>
internal sealed class ChapterRowViewModel(ChapterInclusion chapter, BookWorkflow workflow) : INotifyPropertyChanged
{
    private ChapterInclusion _chapter = chapter;

    public int SpinePosition => _chapter.SpinePosition;

    public string Label => $"{_chapter.SpinePosition}: {_chapter.SourceHref}";

    public bool Included
    {
        get => _chapter.Included;
        set
        {
            if (_chapter.Included == value)
                return;
            ChapterInclusion chapter = _chapter;
            BookSnapshot book = workflow.SetChapterIncluded(chapter, value);
            _chapter = book.Chapters.FirstOrDefault(candidate =>
                    candidate.SpinePosition == chapter.SpinePosition && candidate.SourceHref == chapter.SourceHref)
                ?? chapter with { Included = false };
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
