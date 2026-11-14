using StoneText.App.BookProcessing;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Bulk chapter inclusion: Include all and Include none move every chapter of the live import in
/// one action, and the count line reports what they moved.
/// </summary>
public sealed partial class BookWorkflowImportTests
{
    [Fact]
    public async Task Include_none_and_include_all_move_every_chapter_and_the_count()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) = await ImportAsync(12, "include-bulk");

        Assert.Equal("12 of 12 chapters included", model.ChapterCountText);

        model.IncludeNoneCommand.Execute(null);

        Assert.All(model.Rows, row => Assert.False(row.Included));
        Assert.Empty(workflow.ReadSnapshot().Import!.IncludedChapters);
        Assert.Equal("0 of 12 chapters included", model.ChapterCountText);
        Assert.Equal("0 of 12 chapters included", model.BookScreenStatus);

        model.IncludeAllCommand.Execute(null);

        Assert.All(model.Rows, row => Assert.True(row.Included));
        Assert.Equal(12, workflow.ReadSnapshot().Import!.IncludedChapters.Count);
        Assert.Equal("12 of 12 chapters included", model.ChapterCountText);
    }

    /// <summary>
    /// The old edge window showed only the first and last five rows, so a middle chapter had no
    /// row; the bulk actions must rewrite every chapter of the import, this one included.
    /// </summary>
    [Fact]
    public async Task Bulk_inclusion_reaches_a_chapter_outside_the_old_edge_window()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) = await ImportAsync(12, "include-middle");

        Assert.Contains(model.Rows, row => row.SpinePosition == 7);
        Assert.True(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 7).Included);

        model.IncludeNoneCommand.Execute(null);

        Assert.False(workflow.ReadSnapshot().Chapters.Single(chapter => chapter.SpinePosition == 7).Included);
        Assert.DoesNotContain(model.Rows, row => row.Included);
    }
}
