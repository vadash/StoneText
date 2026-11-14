using System.Windows.Input;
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
/// The window's keyboard surface at the view-model seam: the one gesture table the window binds,
/// the page primary action it routes, Escape's staged-bar dismissal, and the chapter inclusion
/// toggle. The real key gestures belong to the smoke run; these tests name the commands.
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

    /// <summary>
    /// The window's own order: import through the view model, then analyze, so the chapter and
    /// review rows exist exactly as they do for a user who works from the Book screen.
    /// </summary>
    private static async Task<MainWindowViewModel> AnalyzedModelAsync(string caseDirectory)
    {
        string epub = TwoChapterEpub(caseDirectory);
        BookWorkflow workflow = BookWorkflowFixture.Open(
            NewDataRoot(caseDirectory),
            analyzeRun: (_, _, _, _) => AnalysisResult.FromJson(ThreeCharacters, "shortcut"));
        MainWindowViewModel model = ShellModel(workflow);
        await model.RequestImportAsync(epub);
        await model.AnalyzeAsync();
        Assert.True(string.IsNullOrEmpty(model.BookFailureText), model.BookFailureText);
        return model;
    }

    [Fact]
    public void The_shortcut_table_is_exactly_the_nine_named_gestures()
    {
        (Key Key, ModifierKeys Modifiers, ShortcutAction Action)[] expected =
        [
            (Key.D1, ModifierKeys.Control, ShortcutAction.ShowBook),
            (Key.D2, ModifierKeys.Control, ShortcutAction.ShowReview),
            (Key.D3, ModifierKeys.Control, ShortcutAction.ShowCasting),
            (Key.D4, ModifierKeys.Control, ShortcutAction.ShowConversion),
            (Key.OemComma, ModifierKeys.Control, ShortcutAction.ShowSettings),
            (Key.O, ModifierKeys.Control, ShortcutAction.Import),
            (Key.Enter, ModifierKeys.Control, ShortcutAction.PrimaryAction),
            (Key.Oem3, ModifierKeys.Control, ShortcutAction.ToggleActivity),
            (Key.Escape, ModifierKeys.None, ShortcutAction.DismissStagedBar),
        ];

        Assert.Equal(9, WindowShortcuts.All.Count);
        Assert.Equal(
            expected,
            WindowShortcuts.All.Select(shortcut => (shortcut.Key, shortcut.Modifiers, shortcut.Action)));
    }

    [Fact]
    public void No_bare_digit_and_no_screen_without_a_shortcut_gains_a_gesture()
    {
        Key[] digits =
        [
            Key.D0, Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D6, Key.D7, Key.D8, Key.D9,
            Key.NumPad0, Key.NumPad1, Key.NumPad2, Key.NumPad3, Key.NumPad4,
            Key.NumPad5, Key.NumPad6, Key.NumPad7, Key.NumPad8, Key.NumPad9,
        ];

        Assert.DoesNotContain(
            WindowShortcuts.All,
            shortcut => shortcut.Modifiers == ModifierKeys.None && digits.Contains(shortcut.Key));
        Assert.DoesNotContain(Enum.GetNames<ShortcutAction>(), name => name.Contains("CarryOver", StringComparison.Ordinal));
        Assert.DoesNotContain(Enum.GetNames<ShortcutAction>(), name => name.Contains("Voice", StringComparison.Ordinal));
        // One gesture names one action: two rows on the same key and modifiers would fight.
        Assert.Equal(
            WindowShortcuts.All.Count,
            WindowShortcuts.All.Select(shortcut => (shortcut.Key, shortcut.Modifiers)).Distinct().Count());
    }

    [Fact]
    public void Each_shortcut_routes_to_the_shell_command_it_names()
    {
        MainWindowViewModel model = BlankModel(WorkPaths.NewCaseDirectory("shortcut-routes"));

        Assert.Same(model.ShowBookCommand, WindowShortcuts.CommandFor(model, ShortcutAction.ShowBook));
        Assert.Same(model.ShowReviewCommand, WindowShortcuts.CommandFor(model, ShortcutAction.ShowReview));
        Assert.Same(model.ShowCastingCommand, WindowShortcuts.CommandFor(model, ShortcutAction.ShowCasting));
        Assert.Same(model.ShowConversionCommand, WindowShortcuts.CommandFor(model, ShortcutAction.ShowConversion));
        Assert.Same(model.ShowSettingsCommand, WindowShortcuts.CommandFor(model, ShortcutAction.ShowSettings));
        Assert.Same(model.ImportCommand, WindowShortcuts.CommandFor(model, ShortcutAction.Import));
        Assert.Same(model.PrimaryActionCommand, WindowShortcuts.CommandFor(model, ShortcutAction.PrimaryAction));
        Assert.Same(
            model.Activity.ToggleExpandedCommand,
            WindowShortcuts.CommandFor(model, ShortcutAction.ToggleActivity));
        Assert.Same(
            model.DismissStagedBarCommand,
            WindowShortcuts.CommandFor(model, ShortcutAction.DismissStagedBar));

        // Carry-over and Voice have no gesture, so neither screen command is reachable from the table.
        IReadOnlyList<ICommand> routed =
            [.. WindowShortcuts.All.Select(shortcut => WindowShortcuts.CommandFor(model, shortcut.Action))];
        Assert.DoesNotContain(model.ShowCarryOverCommand, routed);
        Assert.DoesNotContain(model.ShowVoiceCommand, routed);
    }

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
    public async Task The_book_page_with_a_fresh_import_offers_analyze_as_its_primary_action()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shortcut-primary-book-imported");
        string epub = TwoChapterEpub(caseDirectory);
        MainWindowViewModel model = ShellModel(BookWorkflowFixture.Open(NewDataRoot(caseDirectory)));

        await model.RequestImportAsync(epub);

        Assert.True(model.IsBookActive);
        Assert.True(model.AnalyzeCommand.CanExecute(null));
        Assert.True(model.PrimaryActionCommand.CanExecute(null));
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
    public async Task The_review_page_with_rows_sends_its_primary_to_casting()
    {
        MainWindowViewModel model = await AnalyzedModelAsync(WorkPaths.NewCaseDirectory("shortcut-primary-review"));

        Assert.True(model.IsReviewActive);
        Assert.True(model.HasReviewRows);
        Assert.True(model.PrimaryActionCommand.CanExecute(null));

        model.PrimaryActionCommand.Execute(null);

        Assert.True(model.IsCastingActive);
    }

    [Fact]
    public void The_casting_page_has_no_primary_action_until_the_cast_is_ready()
    {
        MainWindowViewModel model = BlankModel(WorkPaths.NewCaseDirectory("shortcut-primary-casting"));
        model.ShowCastingCommand.Execute(null);

        Assert.True(model.IsCastingActive);
        Assert.False(model.Casting.IsReady);
        Assert.False(model.PrimaryActionCommand.CanExecute(null));

        model.PrimaryActionCommand.Execute(null);

        Assert.True(model.IsCastingActive);
    }

    [Fact]
    public void The_casting_page_with_a_ready_cast_offers_its_primary_action()
    {
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("shortcut-primary-casting-ready"), provider);
        MainWindowViewModel model = ShellModel(ready.Workflow);

        model.ShowCastingCommand.Execute(null);

        Assert.True(model.IsCastingActive);
        Assert.True(model.Casting.IsReady);
        Assert.True(model.PrimaryActionCommand.CanExecute(null));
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
    public async Task Escape_dismisses_the_staged_merge_bar()
    {
        MainWindowViewModel model = await AnalyzedModelAsync(WorkPaths.NewCaseDirectory("shortcut-escape-merge"));
        Assert.False(model.DismissStagedBarCommand.CanExecute(null));
        CharacterReviewRowViewModel[] selection = [model.ReviewRows[0], model.ReviewRows[1]];
        model.StageMergeCommand.Execute(selection);
        Assert.True(model.IsMergeStaged);
        Assert.True(model.DismissStagedBarCommand.CanExecute(null));

        model.DismissStagedBarCommand.Execute(null);

        Assert.False(model.IsMergeStaged);
        Assert.Equal("", model.MergePromptText);
        Assert.Equal(3, model.ReviewRows.Count);
        Assert.False(model.DismissStagedBarCommand.CanExecute(null));
    }

    [Fact]
    public async Task Escape_dismisses_the_staged_replace_bar()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shortcut-escape-replace");
        MainWindowViewModel model = await AnalyzedModelAsync(caseDirectory);
        string second = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Second book body")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "second.epub");

        await model.RequestImportAsync(second);

        Assert.True(model.IsReplaceStaged);
        Assert.Contains("second.epub", model.ReplaceBarText, StringComparison.Ordinal);
        Assert.True(model.DismissStagedBarCommand.CanExecute(null));

        model.DismissStagedBarCommand.Execute(null);

        Assert.False(model.IsReplaceStaged);
        Assert.Equal("", model.ReplaceBarText);
        Assert.True(model.HasBook);
        Assert.False(model.DismissStagedBarCommand.CanExecute(null));
    }

    [Fact]
    public async Task Escape_dismisses_the_staged_replace_bar_before_the_staged_merge_bar()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shortcut-escape-both-bars");
        MainWindowViewModel model = await AnalyzedModelAsync(caseDirectory);
        string second = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Second book body")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, "second.epub");
        model.StageMergeCommand.Execute(new[] { model.ReviewRows[0], model.ReviewRows[1] });
        await model.RequestImportAsync(second);

        Assert.True(model.IsMergeStaged);
        Assert.True(model.IsReplaceStaged);

        model.DismissStagedBarCommand.Execute(null);

        Assert.False(model.IsReplaceStaged);
        Assert.True(model.IsMergeStaged);

        model.DismissStagedBarCommand.Execute(null);

        Assert.False(model.IsMergeStaged);
        Assert.False(model.DismissStagedBarCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_chapter_toggle_excludes_and_includes_the_row_it_receives()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shortcut-toggle-row");
        string epub = TwoChapterEpub(caseDirectory);
        MainWindowViewModel model = ShellModel(BookWorkflowFixture.Open(NewDataRoot(caseDirectory)));
        await model.RequestImportAsync(epub);
        ChapterRowViewModel first = model.Rows[0];
        Assert.Equal("2 of 2 chapters included", model.ChapterCountText);
        Assert.True(model.ToggleChapterInclusionCommand.CanExecute(first));

        model.ToggleChapterInclusionCommand.Execute(first);

        Assert.False(first.Included);
        Assert.True(model.Rows[1].Included);
        Assert.Equal("1 of 2 chapters included", model.ChapterCountText);

        model.ToggleChapterInclusionCommand.Execute(first);

        Assert.True(first.Included);
        Assert.Equal("2 of 2 chapters included", model.ChapterCountText);
    }

    [Fact]
    public async Task The_chapter_toggle_acts_on_the_first_row_of_a_selection()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("shortcut-toggle-selection");
        string epub = TwoChapterEpub(caseDirectory);
        MainWindowViewModel model = ShellModel(BookWorkflowFixture.Open(NewDataRoot(caseDirectory)));
        await model.RequestImportAsync(epub);

        Assert.False(model.ToggleChapterInclusionCommand.CanExecute(null));
        model.ToggleChapterInclusionCommand.Execute(null);
        Assert.Equal("2 of 2 chapters included", model.ChapterCountText);

        Assert.True(model.ToggleChapterInclusionCommand.CanExecute(model.Rows));
        model.ToggleChapterInclusionCommand.Execute(model.Rows);

        Assert.False(model.Rows[0].Included);
        Assert.True(model.Rows[1].Included);
        Assert.Equal("1 of 2 chapters included", model.ChapterCountText);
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
