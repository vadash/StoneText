using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The shell's primary-action gates, staged-bar dismissal precedence, and locked-book refusal.
/// Real key gestures belong to the smoke run; these tests exercise view-model outcomes.
/// </summary>
public sealed class WindowShortcutTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    /// <summary>Three characters, so merge staging has two rows to capture.</summary>
    private const string ThreeCharacters = """
        {"characters":[
          {"character_id":"1","display_name":"Tom","passage_count":2},
          {"character_id":"2","display_name":"Anna","passage_count":2},
          {"character_id":"3","display_name":"Bea","passage_count":1}]}
        """;

    private static string NewDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string TwoChapterEpub(string caseDirectory) => EpubBuilder.Book()
        .AddChapter("Text/ch01.xhtml", "Chapter 1 body")
        .AddChapter("Text/ch02.xhtml", "Chapter 2 body")
        .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
        .Build(caseDirectory, "book.epub");

    private static MainWindowViewModel ShellModel(BookWorkflow workflow) =>
        new(
            workflow,
            TtsProviderRegistry.Empty,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot));

    private static MainWindowViewModel BlankModel(string caseDirectory) =>
        ShellModel(BookWorkflowFixture.Open(NewDataRoot(caseDirectory)));

    [Fact]
    public void The_book_page_has_no_primary_action_without_a_book()
    {
        MainWindowViewModel model = BlankModel(WorkPaths.NewCaseDirectory("shortcut-primary-book"));

        Assert.True(model.IsBookActive);
        Assert.False(model.PrimaryActionCommand.CanExecute(null));

        model.PrimaryActionCommand.Execute(null);

        Assert.True(model.IsBookActive);
        Assert.False(model.HasBookFailure);
    }

    [Fact]
    public void The_review_page_without_rows_sends_its_primary_to_book()
    {
        MainWindowViewModel model = BlankModel(WorkPaths.NewCaseDirectory("shortcut-primary-review-empty"));
        model.ShowReviewCommand.Execute(null);

        Assert.True(model.IsReviewActive);
        Assert.False(model.HasReviewRows);
        Assert.True(model.PrimaryActionCommand.CanExecute(null));

        model.PrimaryActionCommand.Execute(null);

        Assert.True(model.IsBookActive);
    }

    [Fact]
    public void The_casting_primary_opens_only_after_the_cast_becomes_ready()
    {
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("shortcut-primary-casting-transition"), provider, assignVoices: false);
        MainWindowViewModel model = ShellModel(ready.Workflow);

        model.ShowCastingCommand.Execute(null);

        Assert.True(model.IsCastingActive);
        Assert.False(model.Casting.IsReady);
        Assert.False(model.PrimaryActionCommand.CanExecute(null));
        model.PrimaryActionCommand.Execute(null);
        Assert.True(model.IsCastingActive);

        ReadyWorkflow.AssignEveryRole(ready.Workflow);
        model.Casting.RefreshRoles();

        Assert.True(model.Casting.IsReady);
        Assert.True(model.PrimaryActionCommand.CanExecute(null));
        model.PrimaryActionCommand.Execute(null);
        Assert.True(model.IsConversionActive);
    }

    [Fact]
    public void The_conversion_page_has_no_primary_action_while_start_is_refused()
    {
        MainWindowViewModel model = BlankModel(WorkPaths.NewCaseDirectory("shortcut-primary-conversion"));
        model.ShowConversionCommand.Execute(null);

        Assert.True(model.IsConversionActive);
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.False(model.PrimaryActionCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_conversion_page_offers_resume_as_its_primary_action_while_a_recovery_stands()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("shortcut-primary-recovery"), commits: 1);
        MainWindowViewModel model = ShellModel(ready.Workflow);

        model.ShowConversionCommand.Execute(null);

        Assert.True(model.IsConversionActive);
        Assert.True(model.IsRecoveryOffered);
        Assert.True(model.ResumeConversionCommand.CanExecute(null));
        Assert.False(model.StartConversionCommand.CanExecute(null));
        Assert.True(model.PrimaryActionCommand.CanExecute(null));
    }

    [Fact]
    public void The_settings_and_voice_pages_have_no_primary_action()
    {
        MainWindowViewModel model = BlankModel(WorkPaths.NewCaseDirectory("shortcut-primary-settings"));

        model.ShowSettingsCommand.Execute(null);

        Assert.True(model.IsSettingsActive);
        Assert.False(model.PrimaryActionCommand.CanExecute(null));

        model.ShowVoiceCommand.Execute(null);

        Assert.True(model.IsVoiceActive);
        Assert.False(model.PrimaryActionCommand.CanExecute(null));
    }

    [Fact]
    public async Task Escape_dismisses_replace_before_merge_and_keeps_the_live_book()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shortcut-escape-precedence");
        string epub = TwoChapterEpub(caseDirectory);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        var registry = new TtsProviderRegistry(provider, ScriptedProviderDescriptions.OfflineCastingProvider());
        BookWorkflow workflow = BookWorkflowFixture.Open(
            NewDataRoot(caseDirectory),
            analyzeRun: (_, _, _, _) => AnalysisResult.FromJson(ThreeCharacters, "shortcut"),
            providers: registry);
        var model = TestViewModels.MainWindow(
            workflow,
            registry,
            MarshalInline,
            TestSettings.For(workflow.DataRoot),
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot));
        await model.RequestImportAsync(epub);
        await model.AnalyzeAsync();
        workflow.RefreshCatalog(CancellationToken.None);
        ReadyWorkflow.AssignEveryRole(workflow);
        model.Casting.RefreshRoles();
        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        Assert.Equal(3, model.ReviewRows.Count);
        BookSnapshot before = workflow.ReadSnapshot();
        string[] reviewBefore = model.ReviewRows
            .Select(row => $"{row.CharacterId}:{row.Name}:{row.PassageCount}:{row.Aliases}")
            .ToArray();
        string[] castBefore = model.Casting.RoleRows
            .Select(row => $"{row.RoleAutomationId}:{row.AssignmentText}:{row.ProvenanceText}")
            .ToArray();
        var assignmentsBefore = before.Cast.RoleStates
            .Select(state => (state.Role.RoleKey, state.Assignment))
            .ToArray();
        string second = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Second book body")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "second.epub");

        model.StageMergeCommand.Execute(new[] { model.ReviewRows[0], model.ReviewRows[1] });
        await model.RequestImportAsync(second);

        Assert.True(model.IsMergeStaged);
        Assert.True(model.IsReplaceStaged);
        Assert.True(model.DismissStagedBarCommand.CanExecute(null));

        model.DismissStagedBarCommand.Execute(null);

        Assert.False(model.IsReplaceStaged);
        Assert.Equal("", model.ReplaceBarText);
        Assert.True(model.IsMergeStaged);
        Assert.True(model.DismissStagedBarCommand.CanExecute(null));

        model.DismissStagedBarCommand.Execute(null);

        Assert.False(model.IsMergeStaged);
        Assert.Equal("", model.MergePromptText);
        Assert.False(model.DismissStagedBarCommand.CanExecute(null));
        BookSnapshot after = workflow.ReadSnapshot();
        Assert.Same(before.Import, after.Import);
        Assert.Same(before.Analysis, after.Analysis);
        Assert.Equal(before.Chapters, after.Chapters);
        Assert.Equal(before.Cast.Roles, after.Cast.Roles);
        Assert.Equal(
            assignmentsBefore,
            after.Cast.RoleStates.Select(state => (state.Role.RoleKey, state.Assignment)).ToArray());
        Assert.Equal(
            reviewBefore,
            model.ReviewRows.Select(row => $"{row.CharacterId}:{row.Name}:{row.PassageCount}:{row.Aliases}").ToArray());
        Assert.Equal(
            castBefore,
            model.Casting.RoleRows.Select(row => $"{row.RoleAutomationId}:{row.AssignmentText}:{row.ProvenanceText}").ToArray());
        Assert.True(model.HasBook);
    }

    [Fact]
    public async Task The_chapter_toggle_is_refused_on_a_locked_book()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("shortcut-toggle-locked"), commits: 1);
        MainWindowViewModel model = ShellModel(ready.Workflow);
        ChapterRowViewModel row = new(ready.Workflow.ReadSnapshot().Chapters[0], ready.Workflow);

        Assert.True(model.HasBookLock);
        Assert.False(model.CanEditInclusion);
        Assert.False(model.ToggleChapterInclusionCommand.CanExecute(row));

        model.ToggleChapterInclusionCommand.Execute(row);

        Assert.True(row.Included);
    }
}
