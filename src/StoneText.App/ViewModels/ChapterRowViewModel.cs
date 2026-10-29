using System.ComponentModel;
using StoneText.App.BookProcessing;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>One edge-view row; the checkbox settles inclusion through the workflow's book gate.</summary>
internal sealed class ChapterRowViewModel(Chapter chapter, BookWorkflow workflow) : INotifyPropertyChanged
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
            try
            {
                workflow.SetChapterIncluded(Chapter, value);
            }
            catch (InvalidOperationException)
            {
                // The book is frozen; the chapter keeps its value.
            }
            catch (ArgumentException)
            {
                // This row names a chapter the live book no longer holds.
            }
            // A refusal changes nothing, so the re-read shows the unchanged state.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
