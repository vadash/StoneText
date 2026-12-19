using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Import;

/// <summary>
/// An import request against a book that already holds analysis or a cast stages an in-window
/// Replace bar instead of clearing that work: the bar names both books, nothing in the live book
/// moves until Replace, and Dismiss leaves the book as it was. Both entries (the Import button and
/// a drop) stage through the same decision.
/// </summary>
public sealed class ReplaceImportTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    private static ScriptedProvider Provider() => new(
        ReadyWorkflow.Catalog(),
        (_, _, _) => throw new NotSupportedException("The Replace tests never synthesize."));

    private static (ReadyWorkflow Ready, MainWindowViewModel Model) AnalyzedBook(
        string caseDirectory, Func<string>? conversionIdSource = null)
    {
        ScriptedProvider provider = Provider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, conversionIdSource: conversionIdSource);
        var model = TestViewModels.MainWindow(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));
        return (ready, model);
    }

    private static string ReplacementEpub(string caseDirectory) => EpubBuilder.Book()
        .AddChapter("Text/new01.xhtml", "Replacement chapter body")
        .Build(caseDirectory, "replacement.epub");

    private static string[] Assignments(BookSnapshot book) =>
        [.. book.Cast.RoleStates.Select(state => $"{state.Role.RoleKey}:{state.Assignment?.Voice}")];

    [Fact]
    public async Task A_drop_on_a_book_with_analysis_stages_the_bar_and_changes_nothing()
    {
        (ReadyWorkflow ready, MainWindowViewModel model) =
            AnalyzedBook(WorkPaths.NewCaseDirectory("replace-stage-analysis"));
        string replacement = ReplacementEpub(WorkPaths.NewCaseDirectory("replace-stage-analysis-source"));
        BookSnapshot before = ready.Workflow.ReadSnapshot();
        int rowsBefore = model.Rows.Count;

        await model.DropAsync([replacement]);

        Assert.True(model.IsReplaceStaged);
        Assert.Contains("ready.epub", model.ReplaceBarText);
        Assert.Contains("replacement.epub", model.ReplaceBarText);
        Assert.False(model.HasBookFailure);
        BookSnapshot after = ready.Workflow.ReadSnapshot();
        Assert.Equal(before.Import!.ConversionId, after.Import!.ConversionId);
        Assert.Same(before.Analysis, after.Analysis);
        Assert.Equal(Assignments(before), Assignments(after));
        Assert.Equal(before.Chapters, after.Chapters);
        Assert.Equal(rowsBefore, model.Rows.Count);
    }

    [Fact]
    public async Task Replace_imports_the_staged_epub_and_clears_the_bar()
    {
        (ReadyWorkflow ready, MainWindowViewModel model) = AnalyzedBook(
            WorkPaths.NewCaseDirectory("replace-run"),
            () => Guid.NewGuid().ToString("D"));
        string replacement = ReplacementEpub(WorkPaths.NewCaseDirectory("replace-run-source"));
        await model.DropAsync([replacement]);

        Assert.True(model.ReplaceCommand.CanExecute(null));
        await model.ReplaceAsync();

        BookSnapshot after = ready.Workflow.ReadSnapshot();
        Assert.Equal("replacement.epub", after.Import!.OriginalFileName);
        Assert.Equal([1], after.Chapters.Select(chapter => chapter.SpinePosition));
        Assert.Equal("Ignored Heading", Assert.Single(after.Chapters).Title);
        Assert.Null(after.Analysis);
        Assert.All(after.Cast.RoleStates, state => Assert.Null(state.Assignment));
        Assert.False(model.HasBookFailure);
        Assert.False(model.IsReplaceStaged);
        Assert.Equal("", model.ReplaceBarText);
        Assert.Single(model.Rows);
    }

    [Fact]
    public void A_cast_without_analysis_still_stages_the_bar()
    {
        ScriptedProvider provider = Provider();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("replace-stage-cast"), provider);
        // The cast is assigned through the workflow's own seam. A live book cannot lose its
        // analysis while keeping its cast, because the analysis publishes the roles and the one
        // restored recovery snapshot that carries a cast without analysis is locked, so the
        // decision seam is driven with the analysis cleared.
        BookSnapshot castOnly = ready.Workflow.ReadSnapshot() with { Analysis = null };

        Assert.True(MainWindowViewModel.HasCast(castOnly));
        Assert.True(MainWindowViewModel.ImportStagesReplace(castOnly));
    }

    [Fact]
    public async Task The_import_button_stages_the_bar_the_same_way_a_drop_does()
    {
        (ReadyWorkflow ready, MainWindowViewModel model) =
            AnalyzedBook(WorkPaths.NewCaseDirectory("replace-stage-button"));
        string replacement = ReplacementEpub(WorkPaths.NewCaseDirectory("replace-stage-button-source"));
        model.PickEpubPath = () => replacement;
        string conversionId = ready.Workflow.ReadSnapshot().Import!.ConversionId;

        await model.ImportAsync();

        Assert.True(model.IsReplaceStaged);
        Assert.Contains("replacement.epub", model.ReplaceBarText);
        Assert.Equal(conversionId, ready.Workflow.ReadSnapshot().Import!.ConversionId);
    }

    [Fact]
    public async Task A_blank_book_still_imports_at_once_and_shows_no_bar()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("replace-stage-blank");
        var workflow = BookWorkflowFixture.Open(Path.Combine(caseDirectory, "data"));
        var model = TestViewModels.MainWindow(workflow, TtsProviderRegistry.Empty, MarshalInline, TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        string replacement = ReplacementEpub(caseDirectory);

        await model.DropAsync([replacement]);

        Assert.False(model.IsReplaceStaged);
        Assert.Equal("", model.ReplaceBarText);
        Assert.Equal("replacement.epub", workflow.ReadSnapshot().Import!.OriginalFileName);
        Assert.False(model.HasBookFailure);
    }

    [Fact]
    public async Task A_second_drop_while_staged_renames_the_staged_book_in_the_bar()
    {
        (_, MainWindowViewModel model) = AnalyzedBook(WorkPaths.NewCaseDirectory("replace-stage-second"));
        string source = WorkPaths.NewCaseDirectory("replace-stage-second-source");
        string first = ReplacementEpub(source);
        string second = EpubBuilder.Book()
            .AddChapter("Text/other.xhtml", "Another chapter body")
            .Build(source, "other.epub");
        await model.DropAsync([first]);

        await model.DropAsync([second]);

        Assert.True(model.IsReplaceStaged);
        Assert.Contains("other.epub", model.ReplaceBarText);
        Assert.DoesNotContain("replacement.epub", model.ReplaceBarText);
    }

    [Fact]
    public async Task Replace_with_the_gate_closed_names_the_lock_and_keeps_the_bar()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("replace-gate-closed");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (_, _, _) => throw new InvalidOperationException("synthesis failed"));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        var model = TestViewModels.MainWindow(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline, TestSettings.For(ready.Workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(ready.Workflow.DataRoot));
        string replacement = ReplacementEpub(WorkPaths.NewCaseDirectory("replace-gate-closed-source"));
        await model.DropAsync([replacement]);
        // The checkpoint lands before synthesis, so a failed run freezes the book after staging.
        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));
        Assert.True(ready.Workflow.ReadSnapshot().IsBookLocked);
        BookSnapshot before = ready.Workflow.ReadSnapshot();
        // The button itself is disabled while the gate is closed, so the refusal below covers the
        // race of a gate closing between the click and the staged import.
        Assert.False(model.ReplaceCommand.CanExecute(null));

        await model.ReplaceAsync();

        Assert.StartsWith("Import refused: ", model.BookFailureText);
        Assert.Contains("unfinished conversion", model.BookFailureText);
        Assert.True(model.IsReplaceStaged);
        BookSnapshot after = ready.Workflow.ReadSnapshot();
        Assert.Equal(before.Import!.ConversionId, after.Import!.ConversionId);
        Assert.Same(before.Analysis, after.Analysis);
        Assert.Equal(Assignments(before), Assignments(after));
    }

    [Fact]
    public async Task Dismiss_clears_the_bar_and_leaves_the_live_book_as_it_was()
    {
        (ReadyWorkflow ready, MainWindowViewModel model) =
            AnalyzedBook(WorkPaths.NewCaseDirectory("replace-dismiss"));
        string replacement = ReplacementEpub(WorkPaths.NewCaseDirectory("replace-dismiss-source"));
        await model.DropAsync([replacement]);
        BookSnapshot before = ready.Workflow.ReadSnapshot();

        Assert.True(model.DismissReplaceCommand.CanExecute(null));
        model.DismissReplaceCommand.Execute(null);

        Assert.False(model.IsReplaceStaged);
        Assert.Equal("", model.ReplaceBarText);
        Assert.False(model.HasBookFailure);
        Assert.False(model.ReplaceCommand.CanExecute(null));
        BookSnapshot after = ready.Workflow.ReadSnapshot();
        Assert.Equal(before.Import!.ConversionId, after.Import!.ConversionId);
        Assert.Same(before.Analysis, after.Analysis);
        Assert.Equal(Assignments(before), Assignments(after));
    }
}
