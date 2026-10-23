using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// Analysis behavior at the public BookWorkflow seam on deterministic fixtures: included-only
/// input, quotation-record counts with stable ranking, aliases/samples, included-chapter source
/// spans, visible failures, worker exit before review, the import-restart rule, and the
/// review-edit commands over selected rows in the view model.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class AnalysisWorkflowTests
{
    private static int _sequence;

    private static string AttributionEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/cover.xhtml", "Cover art only, no dialogue here.")
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.Chapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.Chapter2Body)
            .SetSpineOrder("Text/cover.xhtml", "Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "attribution.epub");
    }

    private static BookWorkflow NewWorkflow(string dataRoot)
    {
        string identity = Interlocked.Increment(ref _sequence).ToString("D32");
        return new(dataRoot, () => identity, FixtureAnalyze);
    }

    /// <summary>
    /// The production seam with the bundled worker swapped for the deterministic attribution
    /// fixture worker: same client, same protocol, canned BookNLP output, no big model.
    /// </summary>
    private static AnalysisResult FixtureAnalyze(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress) =>
        FixtureAnalyzeFrom("booknlp_output", job, cancellation, progress);

    private static AnalysisResult FixtureAnalyzeFrom(
        string cannedDirectory, AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        client.Run(new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "attribution_worker.py"),
            WorkingDirectory = job.WorkRoot,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", cannedDirectory),
            ResultFile = job.ResultFile,
            ModelsRoot = job.WorkRoot,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    [Fact]
    public void Analysis_input_is_included_chapters_only_in_spine_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-included-only");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        AnalysisJob? seen = null;
        var workflow = new BookWorkflow(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _) =>
        {
            seen = job;
            File.WriteAllText(job.ResultFile, "{\"characters\":[]}");
            return AnalysisResult.FromJson("{\"characters\":[]}", job.ResultFile);
        });
        workflow.Import(epub);
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 2).Included = false;
        workflow.Analyze();

        using JsonDocument input = JsonDocument.Parse(File.ReadAllText(seen!.InputFile));
        Assert.Equal(
            [new { spine_index = 1, source_href = "Text/ch01.xhtml" }],
            input.RootElement.GetProperty("chapters").EnumerateArray().Select(chapter => new
            {
                spine_index = chapter.GetProperty("spine_index").GetInt32(),
                source_href = chapter.GetProperty("source_href").GetString()!,
            }).ToArray());
    }

    [Fact]
    public void Review_ranks_by_passage_count_with_stable_identity_tie_break()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-ranking");
        var workflow = AnalyzedWorkflow(caseDirectory);

        Assert.Equal(
            [("0", "Tom", 2), ("1", "Anna", 2)],
            workflow.CurrentAnalysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
        // Mention-only Sylas (four mentions, zero passages) appears nowhere.
        Assert.DoesNotContain(workflow.CurrentAnalysis.Characters, character => character.CharacterId == "7");
    }

    [Fact]
    public void Equal_counts_rank_by_numeric_identity_with_nonempty_aliases()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-ranking-numeric");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.RankingChapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.RankingChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ranking.epub");
        var workflow = new BookWorkflow(dataRoot, () => "22222222-2222-2222-2222-222222222222",
            (job, token, progress) => FixtureAnalyzeFrom("booknlp_output_ranking", job, token, progress));
        workflow.Import(epub);
        workflow.Analyze();

        // Counts descend (4, 2, 2, 2); equal counts break numerically (8, 23, 31), never
        // lexicographically ("23" < "31" < "8"). Aliases flow through to the review.
        Assert.Equal(
            [("5", "Zoë", 4), ("8", "Annamary", 2), ("23", "Bea", 2), ("31", "Cy", 2)],
            workflow.CurrentAnalysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
        Assert.Equal(["Zoe Smith"], workflow.CurrentAnalysis.Characters[0].Aliases);
        Assert.Equal(["Ana"], workflow.CurrentAnalysis.Characters[1].Aliases);
        // Mention-only Mention Only (nine mentions, zero passages) outranks nothing.
        Assert.DoesNotContain(workflow.CurrentAnalysis.Characters, character => character.CharacterId == "40");
    }

    [Fact]
    public void Samples_are_exact_source_spans_across_nonascii_and_astral_text()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-samples-spans");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", AnalysisFixtures.RankingChapter1Body)
            .AddChapter("Text/ch02.xhtml", AnalysisFixtures.RankingChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ranking.epub");
        var workflow = new BookWorkflow(dataRoot, () => "33333333-3333-3333-3333-333333333333",
            (job, token, progress) => FixtureAnalyzeFrom("booknlp_output_ranking", job, token, progress));
        workflow.Import(epub);
        workflow.Analyze();

        CharacterReview zoe = workflow.CurrentAnalysis!.Characters.Single(character => character.CharacterId == "5");
        // Four passages yield at most three samples (the visible cap); each is the exact source
        // text of its mapped span: the astral emoji and the non-ASCII name survive as the book
        // wrote them, not re-spaced token text.
        Assert.Equal(3, zoe.Samples.Count);
        Assert.Equal("\"Go 🌻 now!\"", zoe.Samples[0]);
        Assert.Equal("\"Faster!\"", zoe.Samples[1]);
        Assert.Equal("Zoë waved.", zoe.Samples[2]);
        foreach ((SourceSpan span, string sample) in zoe.Spans.Zip(zoe.Samples))
        {
            Chapter chapter = workflow.CurrentImport!.Chapters.Single(candidate => candidate.SpineIndex == span.SpineIndex);
            Assert.Equal(sample, chapter.Text[span.CharStart..span.CharEnd]);
        }
        Assert.Contains("🌻", zoe.Samples[0]);
        Assert.Contains("Zoë", zoe.Samples[2]);
    }

    [Fact]
    public void Review_carries_aliases_and_representative_samples()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-aliases");
        var workflow = AnalyzedWorkflow(caseDirectory);

        CharacterReview tom = workflow.CurrentAnalysis!.Characters[0];
        Assert.Equal("Tom", tom.DisplayName);
        Assert.Empty(tom.Aliases);
        Assert.Equal(2, tom.Samples.Count);
        Assert.Contains(tom.Samples, sample => sample.Contains("Hello there. How are you?", StringComparison.Ordinal));
        Assert.Contains(tom.Samples, sample => sample.Contains("Yes.", StringComparison.Ordinal));

        CharacterReview anna = workflow.CurrentAnalysis!.Characters[1];
        Assert.Equal("Anna", anna.DisplayName);
        Assert.Contains(anna.Samples, sample => sample.Contains("I am fine.", StringComparison.Ordinal));
    }

    [Fact]
    public void Passages_map_to_included_chapter_source_spans_exactly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-spans");
        var workflow = AnalyzedWorkflow(caseDirectory);

        Chapter chapterOne = workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 1);
        Chapter chapterTwo = workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 2);
        var tom = workflow.CurrentAnalysis!.Characters.Single(character => character.CharacterId == "0");
        Assert.Equal(
            [(1, "\"Hello there. How are you?\""), (2, "\"Yes.\"")],
            tom.Spans.Select(span => (span.SpineIndex,
                (span.SpineIndex == 1 ? chapterOne.Text : chapterTwo.Text)[span.CharStart..span.CharEnd])).ToArray());
        Assert.All(tom.Spans, span => Assert.Contains(
            span.SourceHref, new[] { "Text/ch01.xhtml", "Text/ch02.xhtml" }));
    }

    [Fact]
    public void Analysis_failure_is_visible_never_partial_and_requires_fresh_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-failure");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        var workflow = new BookWorkflow(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _) =>
        {
            using var jobObject = JobObject.CreateKillOnClose();
            var client = new BookNlpWorkerClient(jobObject);
            client.Run(new WorkerRunOptions
            {
                PythonExecutable = python,
                WorkerScript = Path.Combine(scripts, "fault_worker.py"),
                WorkerArguments = "--mode wrong-version",
                WorkingDirectory = job.WorkRoot,
                ChildEnvironment = job.ChildEnvironment,
                InputFile = job.InputFile,
                OutputDirectory = job.WorkRoot,
                ResultFile = job.ResultFile,
                ModelsRoot = job.WorkRoot,
                HandshakeTimeout = TimeSpan.FromSeconds(60),
                TotalTimeout = TimeSpan.FromMinutes(5),
            }, token);
            throw new InvalidOperationException("unreachable: the wrong-version worker must fail");
        });
        workflow.Import(epub);
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        Assert.Equal(AnalysisFailureKind.VersionMismatch, failure.Kind);
        Assert.Null(workflow.CurrentAnalysis);
        Assert.False(File.Exists(Path.Combine(workflow.CurrentImport!.WorkRoot, "analysis", "result.json")));
        // A retried analysis on the same conversion is refused: restart begins at import.
        Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        // A fresh import resets the analysis state with a fresh conversion identity.
        string freshId = "11111111-1111-1111-1111-111111111111";
        var reopened = new BookWorkflow(dataRoot, () => freshId, FixtureAnalyze);
        reopened.Import(epub);
        reopened.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        Assert.Null(reopened.CurrentAnalysis);
        reopened.Analyze();
        Assert.Equal(2, reopened.CurrentAnalysis!.Characters.Count);
    }

    [Fact]
    public void Analyze_without_import_fails_visibly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-no-import");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = NewWorkflow(dataRoot);

        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        Assert.Contains("import an EPUB first", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cancellation_at_the_workflow_seam_is_visible_and_requires_fresh_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-cancel-seam");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = new BookWorkflow(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _) =>
        {
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            throw new AnalysisFailedException("Analysis was cancelled; no result was committed.", AnalysisFailureKind.Cancelled);
        });
        workflow.Import(epub);
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        using var cancellation = new CancellationTokenSource();

        Task run = Task.Run(() => workflow.Analyze(cancellation.Token));
        cancellation.Cancel();
        AnalysisFailedException failure = Assert.Throws<AnalysisFailedException>(() => run.GetAwaiter().GetResult());

        Assert.Equal(AnalysisFailureKind.Cancelled, failure.Kind);
        Assert.Null(workflow.CurrentAnalysis);
        Assert.False(File.Exists(Path.Combine(workflow.CurrentImport!.WorkRoot, "analysis", "result.json")));
        // The cancelled conversion keeps its one-attempt rule: a retry must fail visibly...
        AnalysisFailedException retry = Assert.Throws<AnalysisFailedException>(() => workflow.Analyze());
        Assert.Contains("fresh conversion identity", retry.Message, StringComparison.Ordinal);
        // ...and a fresh import restores a runnable analysis.
        var restarted = new BookWorkflow(dataRoot, () => "11111111-1111-1111-1111-111111111111", FixtureAnalyze);
        restarted.Import(epub);
        restarted.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        restarted.Analyze();
        Assert.Equal(2, restarted.CurrentAnalysis!.Characters.Count);
    }

    [Fact]
    public async Task Review_rows_reach_the_view_model_and_failures_surface()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        var model = new MainWindowViewModel(workflow, action => action()) { PickEpubPath = () => epub };
        await model.ImportAsync();
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;

        await model.AnalyzeAsync();

        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal("Tom", model.ReviewRows[0].Name);
        Assert.Equal(2, model.ReviewRows[0].PassageCount);
        // Samples render as their own source-span lines, up to three per row.
        Assert.Equal(2, model.ReviewRows[0].Samples.Count);
        Assert.Contains("\"Hello there. How are you?\"", model.ReviewRows[0].Samples[0], StringComparison.Ordinal);
        Assert.Contains("\"Yes.\"", model.ReviewRows[0].Samples[1], StringComparison.Ordinal);

        // A failing analysis surfaces through the visible-failure event, never as rows.
        string? visible = null;
        var failingWorkflow = new BookWorkflow(dataRoot, () => "11111111-1111-1111-1111-111111111111", (job, token, _) =>
        {
            (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
            using var jobObject = JobObject.CreateKillOnClose();
            var client = new BookNlpWorkerClient(jobObject);
            client.Run(new WorkerRunOptions
            {
                PythonExecutable = python,
                WorkerScript = Path.Combine(scripts, "fault_worker.py"),
                WorkerArguments = "--mode malformed",
                WorkingDirectory = job.WorkRoot,
                ChildEnvironment = job.ChildEnvironment,
                InputFile = job.InputFile,
                OutputDirectory = job.WorkRoot,
                ResultFile = job.ResultFile,
                ModelsRoot = job.WorkRoot,
            }, token);
            throw new InvalidOperationException("unreachable");
        });
        var failingModel = new MainWindowViewModel(failingWorkflow, action => action());
        failingModel.AnalysisFailed += message => visible = message;
        await failingModel.ImportPathAsync(epub);
        failingWorkflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        await failingModel.AnalyzeAsync();

        Assert.NotNull(visible);
        Assert.Contains("Malformed worker response", visible, StringComparison.Ordinal);
        Assert.Empty(failingModel.ReviewRows);
        // The failed attempt spent the conversion's one analysis: the command gates until a
        // fresh import, so no repeat click can re-enter the workflow's already-ran guard.
        Assert.False(failingModel.AnalyzeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Analyze_command_gates_after_a_completed_attempt_until_fresh_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-gate");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        // A fresh conversion identity per import: the workflow must allow the retry only as a
        // new conversion, never on the spent one.
        var workflow = new BookWorkflow(dataRoot, () => Guid.NewGuid().ToString("D"), FixtureAnalyze);
        var model = new MainWindowViewModel(workflow, action => action()) { PickEpubPath = () => epub };

        // No import yet: nothing to analyze.
        Assert.False(model.AnalyzeCommand.CanExecute(null));

        await model.ImportPathAsync(epub);
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        Assert.True(model.AnalyzeCommand.CanExecute(null));

        await model.AnalyzeAsync();

        // Success spends the attempt: the command gates and the review rows stay exactly as
        // produced, with no second worker run behind a repeat click.
        Assert.False(model.AnalyzeCommand.CanExecute(null));
        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal("Tom", model.ReviewRows[0].Name);
        Assert.Equal(2, model.ReviewRows[0].PassageCount);

        // A fresh import is the only reset: new conversion identity, review cleared, Analyze
        // runnable again. The fresh import's chapters start fully included, so the cover is
        // excluded again for the fixture's canned spans, and the second run completes with its
        // own gated end state.
        await model.ImportPathAsync(epub);
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        Assert.True(model.AnalyzeCommand.CanExecute(null));
        Assert.Empty(model.ReviewRows);
        await model.AnalyzeAsync();
        Assert.False(model.AnalyzeCommand.CanExecute(null));
        Assert.Equal(2, model.ReviewRows.Count);
    }

    [Fact]
    public async Task Cancel_command_surfaces_cancellation_and_settles()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-cancel");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = new BookWorkflow(dataRoot, () => "00000000-0000-0000-0000-000000000000", (job, token, _) =>
        {
            while (!token.IsCancellationRequested)
                Thread.Sleep(10);
            throw new AnalysisFailedException("Analysis was cancelled; no result was committed.", AnalysisFailureKind.Cancelled);
        });
        var model = new MainWindowViewModel(workflow, action => action()) { PickEpubPath = () => epub };
        string? visible = null;
        model.AnalysisFailed += message => visible = message;
        int settled = 0;
        model.AnalysisSettled += () => settled++;
        await model.ImportPathAsync(epub);

        Task run = model.AnalyzeAsync();
        Assert.True(model.IsAnalyzing);
        Assert.True(model.CancelAnalysisCommand.CanExecute(null));
        model.CancelAnalysisCommand.Execute(null);
        await run;

        Assert.False(model.IsAnalyzing);
        Assert.False(model.CancelAnalysisCommand.CanExecute(null));
        Assert.Equal(1, settled);
        Assert.Contains("cancelled", visible ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Empty(model.ReviewRows);
    }

    // The manual-merge fixture book: two near-identically named clusters (Anna/Annamary) only a
    // user may combine, every character two passages, each with an alias the ranked row shows.
    // Chapter texts line up with the canned offsets in booknlp_output_merge.
    private const string MergeChapter1Body =
        "Tom said, \"Where is Anna?\" Annamary answered, \"She left.\" Anna spoke, \"Here.\"";
    private const string MergeChapter2Body =
        "Tom left, \"Bye.\" \"Why?\" asked Anna. Annamary said, \"Goodbye now.\" \"Quiet,\" whispered Annamary.";

    private static string MergeEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", MergeChapter1Body)
            .AddChapter("Text/ch02.xhtml", MergeChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "review.epub");
    }

    private static async Task<(BookWorkflow Workflow, MainWindowViewModel Model)> AnalyzedReviewModelAsync(
        string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = MergeEpub(caseDirectory);
        var workflow = new BookWorkflow(dataRoot, () => "88888888-8888-8888-8888-888888888888",
            (job, cancellation, progress) => FixtureAnalyzeFrom("booknlp_output_merge", job, cancellation, progress));
        var model = new MainWindowViewModel(workflow, action => action()) { PickEpubPath = () => epub };
        await model.ImportAsync();
        await model.AnalyzeAsync();
        return (workflow, model);
    }

    [Fact]
    public async Task Rename_command_applies_the_proposed_name_and_keeps_the_attribution()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-rename");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        var model = new MainWindowViewModel(workflow, action => action()) { PickEpubPath = () => epub };
        await model.ImportAsync();
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        await model.AnalyzeAsync();

        CharacterReviewRowViewModel row = model.ReviewRows[0];
        row.IsSelected = true;
        row.ProposedName = "Uncle Tom";
        string[] aliasesBefore = model.ReviewRows.Select(review => review.Aliases).ToArray();
        model.RenameCommand.Execute(null);

        // Only the display name moved. The workflow seam owns the full attribution contract
        // (ReviewWorkflowTests), so this asserts the visible row surface: the stable identity,
        // count, and aliases keep their ranked places while the name changes.
        CharacterReview tom = workflow.CurrentAnalysis!.Characters.Single(character => character.CharacterId == "0");
        Assert.Equal("Uncle Tom", tom.DisplayName);
        Assert.Equal(
            [(1, "0", "Uncle Tom", 2), (2, "1", "Anna", 2)],
            model.ReviewRows.Select(review => (review.Rank, review.CharacterId, review.Name, review.PassageCount)).ToArray());
        Assert.Equal(aliasesBefore, model.ReviewRows.Select(review => review.Aliases).ToArray());
        // The rebuilt review drops the stale selection, re-syncs the proposed name, and gates
        // rename until a row is selected again.
        Assert.All(model.ReviewRows, rebuilt => Assert.False(rebuilt.IsSelected));
        Assert.Equal("Uncle Tom", model.ReviewRows[0].ProposedName);
        Assert.False(model.RenameCommand.CanExecute(null));
    }

    [Fact]
    public async Task Merge_command_combines_the_selected_rows_into_one_ranked_review_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-merge");
        var (workflow, model) = await AnalyzedReviewModelAsync(caseDirectory);
        Assert.Equal(
            ["Tom", "Anna", "Annamary"],
            model.ReviewRows.Select(review => review.Name).ToArray());

        model.ReviewRows[1].IsSelected = true;
        model.ReviewRows[2].IsSelected = true;
        model.MergeCommand.Execute(null);

        // Exactly the two selected characters merged: the stable smaller identity survives,
        // the merged row outranks Tom on the summed count, and the row carries the merge
        // membership. The recount and alias-union contract is owned by ReviewWorkflowTests;
        // these are the same facts read off the user-visible rows.
        Assert.Equal(2, model.ReviewRows.Count);
        Assert.Equal(
            [(1, "12", "Anna", 4, "Annette, Mary Ann"), (2, "3", "Tom", 2, "Tommy")],
            model.ReviewRows.Select(review => (review.Rank, review.CharacterId, review.Name, review.PassageCount, review.Aliases)).ToArray());
        Assert.Equal(["12", "15"], model.ReviewRows[0].OriginalIds);
        Assert.Equal(["3"], model.ReviewRows[1].OriginalIds);
        Assert.All(model.ReviewRows, review => Assert.False(review.IsSelected));
        // The rebuild clears the selection, so both edit commands gate again.
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Rename_and_merge_commands_follow_selection_and_gate_every_unavailable_state()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-vm-edit-gates");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = new BookWorkflow(dataRoot, () => "99999999-9999-9999-9999-999999999999",
            (job, token, _) =>
            {
                while (!token.IsCancellationRequested)
                    Thread.Sleep(10);
                throw new AnalysisFailedException("Analysis was cancelled; no result was committed.", AnalysisFailureKind.Cancelled);
            });
        var model = new MainWindowViewModel(workflow, action => action()) { PickEpubPath = () => epub };

        // Unanalysed: no import, then a live import — neither offers review rows to edit.
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));
        await model.ImportPathAsync(epub);
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));

        // Busy: while the worker runs, row edits gate like every other command.
        Task run = model.AnalyzeAsync();
        Assert.True(model.IsAnalyzing);
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));
        model.CancelAnalysisCommand.Execute(null);
        await run;
        Assert.Empty(model.ReviewRows);
        Assert.False(model.RenameCommand.CanExecute(null));
        Assert.False(model.MergeCommand.CanExecute(null));

        // Failed: the visible failure leaves no partial review to edit.
        var failingWorkflow = new BookWorkflow(dataRoot, () => "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", (job, token, _) =>
        {
            (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
            using var jobObject = JobObject.CreateKillOnClose();
            var client = new BookNlpWorkerClient(jobObject);
            client.Run(new WorkerRunOptions
            {
                PythonExecutable = python,
                WorkerScript = Path.Combine(scripts, "fault_worker.py"),
                WorkerArguments = "--mode malformed",
                WorkingDirectory = job.WorkRoot,
                ChildEnvironment = job.ChildEnvironment,
                InputFile = job.InputFile,
                OutputDirectory = job.WorkRoot,
                ResultFile = job.ResultFile,
                ModelsRoot = job.WorkRoot,
            }, token);
            throw new InvalidOperationException("unreachable");
        });
        var failingModel = new MainWindowViewModel(failingWorkflow, action => action());
        string? visible = null;
        failingModel.AnalysisFailed += message => visible = message;
        await failingModel.ImportPathAsync(epub);
        failingWorkflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        await failingModel.AnalyzeAsync();
        Assert.NotNull(visible);
        Assert.Empty(failingModel.ReviewRows);
        Assert.False(failingModel.RenameCommand.CanExecute(null));
        Assert.False(failingModel.MergeCommand.CanExecute(null));

        // Completed: availability follows the selection rules — rename needs exactly one
        // selected row, merge needs two or more.
        var doneWorkflow = new BookWorkflow(dataRoot, () => "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", FixtureAnalyze);
        var doneModel = new MainWindowViewModel(doneWorkflow, action => action()) { PickEpubPath = () => epub };
        await doneModel.ImportPathAsync(epub);
        doneWorkflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        await doneModel.AnalyzeAsync();
        Assert.Equal(2, doneModel.ReviewRows.Count);
        Assert.False(doneModel.RenameCommand.CanExecute(null));
        Assert.False(doneModel.MergeCommand.CanExecute(null));
        doneModel.ReviewRows[0].IsSelected = true;
        Assert.True(doneModel.RenameCommand.CanExecute(null));
        Assert.False(doneModel.MergeCommand.CanExecute(null));
        doneModel.ReviewRows[1].IsSelected = true;
        Assert.False(doneModel.RenameCommand.CanExecute(null));
        Assert.True(doneModel.MergeCommand.CanExecute(null));
    }

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = AttributionEpub(caseDirectory);
        var workflow = NewWorkflow(dataRoot);
        workflow.Import(epub);
        workflow.CurrentImport!.Chapters.Single(chapter => chapter.SpineIndex == 0).Included = false;
        workflow.Analyze();
        return workflow;
    }
}
