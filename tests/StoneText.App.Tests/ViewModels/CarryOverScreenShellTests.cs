using StoneText.App.Activity;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

public sealed class CarryOverScreenShellTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");
    private static readonly Action<Action> MarshalInline = action => action();

    [Fact]
    public void A_book_without_a_source_greys_the_rail_entry_and_asks_for_a_source()
    {
        BookWorkflow workflow = Imported(WorkPaths.NewCaseDirectory("carryover-shell-no-source"), AnalysisOf("Tom"));
        var model = Model(workflow);

        Assert.False(model.ShowCarryOverCommand.CanExecute(null));
        model.ShowScreen(AppScreen.CarryOver);

        Assert.True(model.IsCarryOverActive);
        Assert.Equal("No previous cast", model.CarryOverScreenStatus);
        Assert.Equal("Attach a carry-over source on the Book screen to match characters.", model.CarryOverNoticeText);
        Assert.True(model.HasCarryOverNotice);
        Assert.Equal("", model.CarryOverScreenSourceText);
        Assert.False(model.HasCarryOverSummary);
        Assert.Empty(model.CarryOverCertainRows);
        Assert.Empty(model.CarryOverUncertainRows);
    }

    [Fact]
    public void Review_primary_continues_to_casting_without_a_source()
    {
        BookWorkflow workflow = Imported(WorkPaths.NewCaseDirectory("review-primary-no-source"), AnalysisOf("Tom"));
        var model = Model(workflow);
        model.ShowReviewCommand.Execute(null);

        Assert.True(model.IsReviewActive);
        Assert.False(model.ShowCarryOverCommand.CanExecute(null));
        Assert.True(model.ReviewPrimaryCommand.CanExecute(null));
        model.ReviewPrimaryCommand.Execute(null);

        Assert.Equal(AppScreen.Casting, model.ActiveScreen);
        Assert.False(model.ShowCarryOverCommand.CanExecute(null));
    }

    [Fact]
    public void Attaching_a_source_enables_the_entry_and_the_screen_names_the_file_before_analysis()
    {
        BookWorkflow workflow = Imported(WorkPaths.NewCaseDirectory("carryover-shell-attach"), AnalysisOf("Tom"));
        var model = Model(workflow);
        Assert.False(model.ShowCarryOverCommand.CanExecute(null));

        Attach(workflow, Source("first.json", [Previous("1", "Tom", 1)], Manual("1", Lena)));

        Assert.True(model.ShowCarryOverCommand.CanExecute(null));
        model.ShowCarryOverCommand.Execute(null);

        Assert.True(model.IsCarryOverActive);
        Assert.Equal("From first.json", model.CarryOverScreenSourceText);
        Assert.Equal("Not matched yet", model.CarryOverScreenStatus);
        Assert.Equal("Analyze the book to match characters.", model.CarryOverNoticeText);
        Assert.False(model.HasCarryOverSummary);
        Assert.Equal("", model.CarryOverSummaryText);
        Assert.Empty(model.CarryOverCertainRows);
        Assert.Empty(model.CarryOverUncertainRows);
    }

    [Fact]
    public void A_failed_analysis_says_it_has_not_succeeded()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-failed"),
            (_, _, _, _) => throw new AnalysisFailedException("The model did not answer.", AnalysisFailureKind.WorkerReported));
        Attach(workflow, Source("first.json", [Previous("1", "Tom", 1)], Manual("1", Lena)));

        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        var model = Model(workflow);
        model.ShowScreen(AppScreen.CarryOver);

        Assert.Equal("The analysis has not succeeded.", model.CarryOverNoticeText);
        Assert.False(model.HasCarryOverSummary);
        Assert.Empty(model.CarryOverCertainRows);
        Assert.Empty(model.CarryOverUncertainRows);
        Assert.Equal("Not matched yet", model.CarryOverScreenStatus);
    }

    [Fact]
    public void A_pending_review_navigates_once_and_publishes_summary_notice_and_rail()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-pending"),
            AnalysisOf(Character("2", "Tom", passageCount: 100)));
        Attach(workflow, Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Lena)));
        workflow.Analyze();
        var model = Model(workflow);

        model.AfterCarryOverAnalysis();

        const string summary = "0 selected · 1 certain · 0 uncertain · 0 minor hidden · pending";
        Assert.Equal(AppScreen.CarryOver, model.ActiveScreen);
        Assert.Equal(summary, model.CarryOverSummaryText);
        Assert.Equal(summary, model.CarryOverScreenStatus);
        Assert.True(model.HasCarryOverSummary);
        Assert.False(model.HasCarryOverNotice);
        Assert.Equal("", model.CarryOverNoticeText);
        Assert.Equal("From first.json", model.CarryOverScreenSourceText);
        Assert.True(model.HasCarryOverCertain);
        Assert.False(model.HasCarryOverUncertain);
        CarryOverRow row = Assert.Single(model.CarryOverCertainRows);
        Assert.Equal("Tom · 100", row.ThisBookText);
        Assert.Equal("pending", row.StateText);
    }

    [Fact]
    public void An_all_minor_review_keeps_summary_and_rail_and_explains_the_empty_groups()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-minor"),
            AnalysisOf(Character("2", "Tom", passageCount: 1)));
        Attach(workflow, Source("first.json", [Previous("1", "Tom", 1)], Manual("1", Lena)));
        workflow.Analyze();
        var model = Model(workflow);

        model.AfterCarryOverAnalysis();

        const string summary = "0 selected · 0 certain · 0 uncertain · 1 minor hidden · pending";
        Assert.Equal(summary, model.CarryOverSummaryText);
        Assert.Equal(summary, model.CarryOverScreenStatus);
        Assert.Equal("All matched characters are hidden as minor.", model.CarryOverNoticeText);
        Assert.True(model.HasCarryOverNotice);
        Assert.False(model.HasCarryOverCertain);
        Assert.False(model.HasCarryOverUncertain);
        Assert.Empty(model.CarryOverCertainRows);
        Assert.Empty(model.CarryOverUncertainRows);
    }

    [Fact]
    public void An_important_unmatched_source_has_an_uncertain_row_and_notice()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-unmatched"),
            AnalysisOf(Character("2", "Tom", passageCount: 100)));
        Attach(workflow, Source("first.json", [Previous("1", "Drake", 60)]));
        workflow.Analyze();
        var model = Model(workflow);

        model.AfterCarryOverAnalysis();

        const string summary = "0 selected · 0 certain · 1 uncertain · 0 minor hidden · pending";
        Assert.Equal(summary, model.CarryOverSummaryText);
        Assert.Equal(summary, model.CarryOverScreenStatus);
        Assert.Equal("Important source characters have no destination match.", model.CarryOverNoticeText);
        Assert.True(model.HasCarryOverNotice);
        Assert.False(model.HasCarryOverCertain);
        Assert.True(model.HasCarryOverUncertain);
        CarryOverRow row = Assert.Single(model.CarryOverUncertainRows);
        Assert.Equal("—", row.ThisBookText);
        Assert.Equal("Drake · 60", row.PreviousBookText);
        Assert.Equal("unmatched", row.MatchText);
    }

    [Fact]
    public void A_review_with_no_candidates_keeps_a_pending_summary_and_no_match_notice()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-no-match"),
            AnalysisOf(Character("2", "Tom", passageCount: 100)));
        Attach(workflow, Source("first.json", [Previous("1", "Nobody", 1)]));
        workflow.Analyze();
        var model = Model(workflow);

        model.AfterCarryOverAnalysis();

        const string summary = "0 selected · 0 certain · 0 uncertain · 0 minor hidden · pending";
        Assert.Equal(summary, model.CarryOverSummaryText);
        Assert.Equal(summary, model.CarryOverScreenStatus);
        Assert.Equal("No character name matched the source.", model.CarryOverNoticeText);
        Assert.Empty(model.CarryOverCertainRows);
        Assert.Empty(model.CarryOverUncertainRows);
    }

    [Fact]
    public void Certain_and_uncertain_group_flags_follow_the_projected_rows()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-groups"),
            AnalysisOf(
                Character("2", "Tom", passageCount: 100),
                Character("3", "Huckleberry", passageCount: 90, aliases: ["Huck"])));
        Attach(workflow, Source(
            "first.json",
            [Previous("1", "Tom", 100), Previous("2", "Finn", 100, "Huck")],
            Manual("1", Lena),
            Manual("2", Lena)));
        workflow.Analyze();
        var model = Model(workflow);

        model.AfterCarryOverAnalysis();

        Assert.True(model.HasCarryOverCertain);
        Assert.True(model.HasCarryOverUncertain);
        Assert.Single(model.CarryOverCertainRows);
        Assert.Single(model.CarryOverUncertainRows);
    }

    [Fact]
    public void Uncertain_rows_surface_shared_passages_evidence_and_conflict_text()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-evidence"),
            AnalysisOf(Character("2", "Meena", passageCount: 100, aliases: ["Vora"])));
        Attach(workflow, Source(
            "first.json",
            [Previous("1", "Meena", 100), Previous("2", "Vora", 100)],
            Manual("1", Lena)));
        workflow.Analyze();
        var model = Model(workflow);

        model.AfterCarryOverAnalysis();

        CarryOverRow row = Assert.Single(model.CarryOverUncertainRows);
        Assert.Equal(100, row.SharedPassages);
        Assert.Equal("Exact display-name match.", row.EvidenceText);
        Assert.Contains("Distinctive aliases also match another character.", row.ConflictText);
        Assert.False(row.IsCertain);
    }
    [Fact]
    public void Selection_apply_and_drop_commands_repaint_the_review_without_manual_pairing()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-actions"),
            AnalysisOf(Character("2", "Tom", passageCount: 100)));
        Attach(workflow, Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Lena)));
        workflow.Analyze();
        var model = Model(workflow);
        model.AfterCarryOverAnalysis();
        Assert.False(model.ApplySelectedCarryOverCommand.CanExecute(null));

        model.ToggleCarryOverCandidateCommand.Execute("2");

        Assert.True(model.ApplySelectedCarryOverCommand.CanExecute(null));
        CarryOverRow selected = Assert.Single(model.CarryOverCertainRows);
        Assert.True(selected.Selected);
        Assert.Equal("1 selected · 1 certain · 0 uncertain · 0 minor hidden · pending", model.CarryOverSummaryText);
        model.ApplySelectedCarryOverCommand.Execute(null);
        CarryOverRow applied = Assert.Single(model.CarryOverCertainRows);
        Assert.Equal("applied", applied.StateText);
        Assert.True(applied.CanDrop);
        Assert.False(applied.CanSelect);

        model.DropCarriedVoiceCommand.Execute("2");

        CarryOverRow dropped = Assert.Single(model.CarryOverUncertainRows);
        Assert.Equal("dropped", dropped.StateText);
        Assert.False(dropped.CanDrop);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles.Single(role => role.RoleKey == "2"))!.Assignment);
    }

    [Fact]
    public void Refresh_and_reconfirm_commands_clear_explicit_staleness()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-reconfirm"),
            AnalysisOf(Character("2", "Tom", passageCount: 100)));
        Attach(workflow, Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Lena)));
        workflow.Analyze();
        var model = Model(workflow);
        model.AfterCarryOverAnalysis();
        model.SelectCertainCarryOverCommand.Execute(null);
        model.ApplySelectedCarryOverCommand.Execute(null);
        workflow.RenameCharacter("2", "Tommy");
        model.AfterCarryOverAnalysis();

        CarryOverRow stale = Assert.Single(model.CarryOverUncertainRows);
        Assert.Equal("stale", stale.StateText);
        Assert.True(stale.CanReconfirm);
        model.RefreshCarryOverMatchesCommand.Execute(null);
        Assert.True(model.CarryOverUncertainRows.Single(row => row.RoleKey == "2").CanReconfirm);
        model.ReconfirmCarriedVoiceCommand.Execute("2");

        CarryOverRow confirmed = model.CarryOverCertainRows.Single(row => row.RoleKey == "2");
        Assert.Equal("applied", confirmed.StateText);
        Assert.False(confirmed.CanReconfirm);
    }
    [Fact]
    public void Attaching_after_analysis_enables_refresh_and_explains_the_invalidated_review()
    {
        BookWorkflow workflow = Imported(
            WorkPaths.NewCaseDirectory("carryover-shell-attach-after"),
            AnalysisOf(Character("2", "Tom", passageCount: 100)));
        workflow.Analyze();
        Attach(workflow, Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Lena)));
        var model = Model(workflow);

        model.ShowScreen(AppScreen.CarryOver);

        Assert.Equal("Refresh matches needed", model.CarryOverScreenStatus);
        Assert.Equal("Refresh matches to review this source.", model.CarryOverNoticeText);
        Assert.True(model.RefreshCarryOverMatchesCommand.CanExecute(null));
        model.RefreshCarryOverMatchesCommand.Execute(null);
        Assert.Single(model.CarryOverCertainRows);
    }



    [Fact]
    public async Task Optional_semantic_help_promotes_a_safe_alias_without_selection_and_reports_activity()
    {
        BookWorkflow workflow = AliasWorkflow(WorkPaths.NewCaseDirectory("carryover-shell-semantic"));
        CarryOverReview reviewed = workflow.ReadSnapshot().CarryOverReview!;
        CarryOverCandidate candidate = reviewed.Candidates.Single();
        var model = Model(workflow, (current, _) =>
        {
            Assert.Same(reviewed, current);
            return Task.FromResult<IReadOnlyList<CarryOverSemanticMatch>>([
                new(candidate.CharacterId, candidate.SourceCharacterId, CarryOverSemanticDecision.Match, CarryOverSemanticConfidence.High, "Same distinctive alias."),
            ]);
        });
        model.AfterCarryOverAnalysis();
        model.Activity.ProblemsOnly = false;
        Assert.True(model.CheckUncertainCarryOverCommand.CanExecute(null));

        await model.CheckUncertainCarryOverAsync();

        CarryOverRow row = Assert.Single(model.CarryOverCertainRows);
        Assert.False(row.Selected);
        Assert.Equal("pending", row.StateText);
        Assert.Equal("Same distinctive alias.", row.EvidenceText);
        Assert.Equal("0 selected · 1 certain · 0 uncertain · 0 minor hidden · pending", model.CarryOverSummaryText);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles.Single(role => role.RoleKey == candidate.CharacterId))!.Assignment);
        Assert.Equal("", model.CarryOverSemanticFailureText);
        Assert.Equal("1 candidate promoted to Certain.", model.CarryOverSemanticStatusText);
        ActivityGroupViewModel group = Assert.Single(model.Activity.Groups);
        Assert.Equal("Check uncertain carry-over", group.Title);
        Assert.Contains(group.Rows, activity => activity.Message.Contains("1 candidate promoted", StringComparison.Ordinal));
        Assert.Contains(group.Rows, activity => activity.Message.Contains("Semantic check complete.", StringComparison.Ordinal));
        Assert.DoesNotContain(group.Rows, activity => activity.Kind == ActivityKind.Error);
    }

    [Fact]
    public async Task Semantic_in_flight_keeps_progress_only_in_Activity_without_page_status_or_percentage()
    {
        BookWorkflow workflow = AliasWorkflow(WorkPaths.NewCaseDirectory("carryover-shell-semantic-inflight"));
        CarryOverReview reviewed = workflow.ReadSnapshot().CarryOverReview!;
        CarryOverCandidate candidate = reviewed.Candidates.Single();
        var completion = new TaskCompletionSource<IReadOnlyList<CarryOverSemanticMatch>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = Model(workflow, (current, _) =>
        {
            Assert.Same(reviewed, current);
            return completion.Task;
        });
        model.AfterCarryOverAnalysis();
        model.Activity.ProblemsOnly = false;

        Task checking = model.CheckUncertainCarryOverAsync();

        Assert.False(checking.IsCompleted);
        Assert.Equal("", model.CarryOverSemanticStatusText);
        Assert.False(model.HasCarryOverSemanticStatus);
        Assert.Equal("", model.CarryOverSemanticFailureText);
        Assert.Null(model.Activity.ProgressPercent);
        Assert.False(model.Activity.HasProgress);
        Assert.NotNull(model.Activity.CurrentRun);
        Assert.Equal(ActivityScope.CarryOver, model.Activity.CurrentRun.Scope);
        Assert.Contains(model.Activity.CurrentRun.Entries, entry => entry.Text.Contains("Checking 1 uncertain candidate.", StringComparison.Ordinal));

        completion.SetResult([
            new(candidate.CharacterId, candidate.SourceCharacterId, CarryOverSemanticDecision.Match, CarryOverSemanticConfidence.High, "Same distinctive alias."),
        ]);
        await checking;

        Assert.Equal("1 candidate promoted to Certain.", model.CarryOverSemanticStatusText);
        Assert.Equal("", model.CarryOverSemanticFailureText);
        Assert.Null(model.Activity.ProgressPercent);
    }

    [Fact]
    public async Task Semantic_failure_keeps_local_matching_and_selection_usable_with_inline_activity_failure()
    {
        BookWorkflow workflow = AliasWorkflow(WorkPaths.NewCaseDirectory("carryover-shell-semantic-failure"));
        var model = Model(workflow, (_, _) => throw new InvalidOperationException("LLM offline"));
        model.AfterCarryOverAnalysis();

        await model.CheckUncertainCarryOverAsync();

        CarryOverRow row = Assert.Single(model.CarryOverUncertainRows);
        Assert.True(row.CanSelect);
        Assert.False(row.Selected);
        Assert.Equal("LLM offline", model.CarryOverSemanticFailureText);
        Assert.True(model.HasCarryOverSemanticFailure);
        Assert.Equal("", model.CarryOverSemanticStatusText);
        Assert.False(model.HasCarryOverSemanticStatus);
        ActivityGroupViewModel group = Assert.Single(model.Activity.Groups);
        Assert.Contains(group.Rows, activity => activity.Kind == ActivityKind.Error && activity.Message.Contains("LLM offline", StringComparison.Ordinal));
        model.ToggleCarryOverCandidateCommand.Execute(row.RoleKey);
        Assert.True(model.ApplySelectedCarryOverCommand.CanExecute(null));
    }

    [Fact]
    public async Task No_usable_llm_entries_report_inline_failure_without_calling_matcher_or_changing_selection()
    {
        BookWorkflow workflow = AliasWorkflow(WorkPaths.NewCaseDirectory("carryover-shell-no-llm-entry"));
        bool invoked = false;
        var model = Model(workflow, (_, _) =>
        {
            invoked = true;
            throw new InvalidOperationException("The matcher must not run without an entry.");
        }, llmEntryCount: 0);
        model.AfterCarryOverAnalysis();
        CarryOverRow row = Assert.Single(model.CarryOverUncertainRows);
        model.ToggleCarryOverCandidateCommand.Execute(row.RoleKey);
        string summaryBefore = model.CarryOverSummaryText;
        Assert.True(model.CheckUncertainCarryOverCommand.CanExecute(null));

        await model.CheckUncertainCarryOverAsync();

        Assert.False(invoked);
        CarryOverRow unchanged = Assert.Single(model.CarryOverUncertainRows);
        Assert.True(unchanged.Selected);
        Assert.True(unchanged.CanSelect);
        Assert.Equal(summaryBefore, model.CarryOverSummaryText);
        Assert.Equal("No online LLM is configured for semantic carry-over checks.", model.CarryOverSemanticFailureText);
        Assert.True(model.HasCarryOverSemanticFailure);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles.Single(role => role.RoleKey == row.RoleKey))!.Assignment);
        ActivityGroupViewModel group = Assert.Single(model.Activity.Groups);
        Assert.Contains(group.Rows, activity => activity.Kind == ActivityKind.Error && activity.Message.Contains("No online LLM is configured", StringComparison.Ordinal));
    }

    [Fact]
    public void No_semantic_service_disables_optional_help_without_disabling_local_alias_selection()
    {
        BookWorkflow workflow = AliasWorkflow(WorkPaths.NewCaseDirectory("carryover-shell-no-semantic"));
        var model = Model(workflow);
        model.AfterCarryOverAnalysis();

        Assert.False(model.CheckUncertainCarryOverCommand.CanExecute(null));
        CarryOverRow row = Assert.Single(model.CarryOverUncertainRows);
        Assert.True(row.CanSelect);
        Assert.Equal("", model.CarryOverSemanticStatusText);
        Assert.Equal("", model.CarryOverSemanticFailureText);
    }

    private static BookWorkflow AliasWorkflow(string caseDirectory)
    {
        BookWorkflow workflow = Imported(
            caseDirectory,
            AnalysisOf(Character("2", "Huckleberry", passageCount: 100, aliases: ["Huck"])));
        Attach(workflow, Source(
            "first.json",
            [Previous("1", "Finn", 100, "Huck")],
            Manual("1", Lena)));
        workflow.Analyze();
        return workflow;
    }

    private static MainWindowViewModel Model(
        BookWorkflow workflow,
        Func<CarryOverReview, CancellationToken, Task<IReadOnlyList<CarryOverSemanticMatch>>>? semanticMatcher = null,
        int? llmEntryCount = null) => new(
        workflow,
        TtsProviderRegistry.Empty,
        MarshalInline,
        TestSettings.For(workflow.DataRoot),
        new ScriptedPreviewPlayer(),
        TestSettings.Document(workflow.DataRoot),
        llmEntryCount: () => llmEntryCount ?? (semanticMatcher is not null ? 1 : 0),
        semanticMatcher: semanticMatcher);

    private static void Attach(BookWorkflow workflow, CarryOverSource source) =>
        workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);

    private static BookWorkflow Imported(string caseDirectory, AnalyzeRun analyze)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        var workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            analyze,
            providers: ScriptedProviderDescriptions.CastingRegistry(
                new ScriptedProvider(Catalog(), NoSynthesis)));
        workflow.RefreshCatalog(CancellationToken.None);
        return workflow;
    }

    private static AnalyzeRun AnalysisOf(params string[] characters) => (_, _, _, _) =>
        AnalysisResult.FromJson("{\"characters\":[" + string.Join(",", characters) + "]}", "inline");

    private static string Character(
        string id,
        string name,
        int passageCount = 1,
        params string[] aliases) =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{name}}","passage_count":{{passageCount}},"aliases":[{{string.Join(",", aliases.Select(alias => $"\"{alias}\""))}}],"pronouns":{},"spans":[]}
        """;

    private static CarryOverSource Source(
        string fileName,
        IReadOnlyList<CarriedCharacter> characters,
        params CarriedAssignment[] assignments) =>
        new(fileName, characters, assignments);

    private static CarriedCharacter Previous(string id, string name, int passages, params string[] aliases) =>
        new(id, name, aliases, "", passages);

    private static CarriedAssignment Manual(string role, VoiceReference voice) =>
        new(role, role, voice.Provider, voice.VoiceId, "manual");

    private static TtsCatalogResult Catalog() => new(
        [Record(Lena, "Lena")],
        "fixture-catalog",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(VoiceReference voice, string name) => new(
        voice,
        BuiltIn: true,
        name,
        Description: null,
        VoiceGender.Unknown,
        VoiceAccent.Us,
        SourceRevision: "fixture-catalog",
        Available: true,
        ProblemReason: null);

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A carry-over screen test never synthesizes.");
}
