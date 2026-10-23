using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// Rename and explicit manual merge on the ranked review at the BookWorkflow seam, on a
/// deterministic fixture book: rename touches only the display name; a merge unites aliases,
/// recounts the already-mapped passages, and keeps every original identity and source span;
/// ranking stays count-descending with the numeric identity tie-break; near-identical names
/// and narrator/unknown roles never merge on their own; no edit ever reruns the analysis.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class ReviewWorkflowTests
{
    // Two near-identically named clusters (Anna/Annamary) that only a user may combine, a
    // rename target with passages in both chapters, an equal-count tie broken numerically,
    // and one unattributed quotation that belongs to no review character.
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

    /// <summary>
    /// The production seam with the bundled worker swapped for the deterministic review
    /// fixture worker: same client, same protocol, canned BookNLP output, no big model.
    /// </summary>
    private static AnalysisResult FixtureAnalyze(
        AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress)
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
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", "booknlp_output_merge"),
            ResultFile = job.ResultFile,
            ModelsRoot = job.WorkRoot,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    private static BookWorkflow AnalyzedMergeWorkflow(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "44444444-4444-4444-4444-444444444444", FixtureAnalyze);
        workflow.Import(MergeEpub(caseDirectory));
        workflow.Analyze();
        return workflow;
    }

    private static CharacterReview Row(BookWorkflow workflow, string characterId) =>
        workflow.CurrentAnalysis!.Characters.Single(character => character.CharacterId == characterId);

    [Fact]
    public void Rename_changes_only_the_display_name()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-rename");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);
        CharacterReview tom = Row(workflow, "3");

        workflow.RenameCharacter("3", "Uncle Tom");

        CharacterReview renamed = Row(workflow, "3");
        Assert.Equal("Uncle Tom", renamed.DisplayName);
        Assert.Equal(tom.CharacterId, renamed.CharacterId);
        Assert.Equal(tom.PassageCount, renamed.PassageCount);
        Assert.Equal(tom.Aliases, renamed.Aliases);
        Assert.Equal(tom.Samples, renamed.Samples);
        Assert.Equal(tom.Spans, renamed.Spans);
        // Ranking stays identity-driven: an alphabetical reading of the new name reorders
        // nothing, and the numeric tie-break keeps 3 before 12 before 15 at equal counts.
        Assert.Equal(
            [("3", "Uncle Tom", 2), ("12", "Anna", 2), ("15", "Annamary", 2)],
            workflow.CurrentAnalysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
    }

    [Fact]
    public void Merge_unites_aliases_recounts_passages_and_keeps_every_original_identity()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-merge");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);
        AnalysisResult before = workflow.CurrentAnalysis!;

        // Call order is irrelevant: the stable identity decides the surviving row.
        workflow.MergeCharacters("15", "12");

        Assert.Equal(
            [("12", 4), ("3", 2)],
            workflow.CurrentAnalysis!.Characters.Select(character =>
                (character.CharacterId, character.PassageCount)).ToArray());
        CharacterReview merged = Row(workflow, "12");
        Assert.Equal("12", merged.CharacterId);
        Assert.Equal(["12", "15"], merged.OriginalIds);
        Assert.Equal(["Annette", "Mary Ann"], merged.Aliases);
        Assert.Equal("Anna", merged.DisplayName);
        // Rows are immutable: the pre-edit result still shows the three original characters.
        Assert.Equal(3, before.Characters.Count);
    }

    [Fact]
    public void Repeated_merge_keeps_all_original_identities_and_the_alias_union()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-merge-repeat");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);

        workflow.MergeCharacters("12", "15");
        workflow.MergeCharacters("3", "12");

        CharacterReview merged = Assert.Single(workflow.CurrentAnalysis!.Characters);
        Assert.Equal("3", merged.CharacterId);
        Assert.Equal(6, merged.PassageCount);
        Assert.Equal(["3", "12", "15"], merged.OriginalIds);
        Assert.Equal(["Tommy", "Annette", "Mary Ann"], merged.Aliases);
    }

    [Fact]
    public void Ranking_after_edits_is_deterministic_with_the_numeric_tie_break()
    {
        string first = WorkPaths.NewCaseDirectory("review-rank-a");
        var workflowA = AnalyzedMergeWorkflow(first);
        // Equal counts break numerically (3 < 12 < 15); lexicographic order would read
        // "12" < "15" < "3".
        Assert.Equal(
            ["3", "12", "15"],
            workflowA.CurrentAnalysis!.Characters.Select(character => character.CharacterId).ToArray());

        workflowA.MergeCharacters("12", "15");
        Assert.Equal(
            ["12", "3"],
            workflowA.CurrentAnalysis!.Characters.Select(character => character.CharacterId).ToArray());

        // Identical inputs rank identically: a second run of the same book and merge.
        var workflowB = AnalyzedMergeWorkflow(WorkPaths.NewCaseDirectory("review-rank-b"));
        workflowB.MergeCharacters("12", "15");
        Assert.Equal(
            workflowA.CurrentAnalysis.Characters.Select(character =>
                (character.CharacterId, character.PassageCount)).ToArray(),
            workflowB.CurrentAnalysis!.Characters.Select(character =>
                (character.CharacterId, character.PassageCount)).ToArray());
    }

    [Fact]
    public void Merged_passages_still_reconstruct_included_chapter_source_spans()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-merge-spans");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);

        workflow.MergeCharacters("12", "15");

        CharacterReview merged = Row(workflow, "12");
        Assert.Equal(4, merged.Spans.Count);
        // Spans keep their chapter's zero-based spine index; each included chapter still
        // holds exactly two of the merged row's passages.
        Assert.Equal(
            [2, 2],
            workflow.CurrentImport!.Chapters.Select(chapter =>
                merged.Spans.Count(span => span.SpineIndex == chapter.SpineIndex)).ToArray());
        foreach (SourceSpan span in merged.Spans)
        {
            Chapter chapter = workflow.CurrentImport!.Chapters.Single(
                candidate => candidate.SpineIndex == span.SpineIndex);
            Assert.Equal(chapter.SourceHref, span.SourceHref);
            Assert.Contains(
                chapter.Text[span.CharStart..span.CharEnd],
                new[] { "\"Here.\"", "\"Why?\"", "\"She left.\"", "\"Goodbye now.\"" });
        }
        // Every surviving sample is the exact source text of one of the merged row's spans.
        string[] spanTexts = merged.Spans.Select(span =>
            workflow.CurrentImport!.Chapters.Single(
                candidate => candidate.SpineIndex == span.SpineIndex).Text[span.CharStart..span.CharEnd]).ToArray();
        Assert.All(merged.Samples, sample => Assert.Contains(sample, spanTexts));
        // The unattributed quotation is nobody's span.
        Assert.DoesNotContain("\"Quiet,\"", spanTexts);
    }

    [Fact]
    public void Near_identical_names_stay_separate_without_an_explicit_merge()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-no-auto-merge");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);

        Assert.Equal(
            [("12", "Anna"), ("15", "Annamary")],
            workflow.CurrentAnalysis!.Characters
                .Where(character => character.CharacterId is "12" or "15")
                .Select(character => (character.CharacterId, character.DisplayName))
                .ToArray());
        Assert.Equal(["Annette"], Row(workflow, "12").Aliases);
        Assert.Equal(["Mary Ann"], Row(workflow, "15").Aliases);
    }

    [Fact]
    public void Narrator_and_unknown_roles_are_never_mergeable_review_rows()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-roles");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);

        // Only attributed characters are review rows; the unattributed "Quiet," passage
        // belongs to no row.
        Assert.Equal(
            ["3", "12", "15"],
            workflow.CurrentAnalysis!.Characters.Select(character => character.CharacterId).ToArray());
        Assert.All(
            workflow.CurrentAnalysis.Characters,
            character => Assert.DoesNotContain("\"Quiet,\"", character.Samples));

        // Narrator/unknown markers and unknown ids are no merge targets and no rename
        // targets; a merge needs at least two distinct review characters. Every refusal
        // leaves the review state untouched.
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("None", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("narrator", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("999", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("3", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters());
        Assert.Throws<ArgumentException>(() => workflow.RenameCharacter("999", "X"));
        Assert.Throws<ArgumentException>(() => workflow.RenameCharacter("None", "X"));
        Assert.Equal(
            ["3", "12", "15"],
            workflow.CurrentAnalysis!.Characters.Select(character => character.CharacterId).ToArray());
    }

    [Fact]
    public void Review_edits_never_rerun_analysis_or_reset_the_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-no-rerun");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        int runs = 0;
        var workflow = new BookWorkflow(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (job, cancellation, progress) =>
            {
                runs++;
                return FixtureAnalyze(job, cancellation, progress);
            });
        workflow.Import(MergeEpub(caseDirectory));
        workflow.Analyze();
        ImportResult import = workflow.CurrentImport!;
        string resultFile = Path.Combine(import.WorkRoot, "analysis", "result.json");
        string resultBefore = File.ReadAllText(resultFile);

        workflow.RenameCharacter("3", "Uncle Tom");
        workflow.MergeCharacters("12", "15");

        Assert.Equal(1, runs);
        Assert.True(workflow.AnalysisAttempted);
        Assert.Same(import, workflow.CurrentImport);
        Assert.Equal(resultBefore, File.ReadAllText(resultFile));
        // Both edits persist in one review: the renamed row and the merged row remain ranked
        // by count; a rerun would restore the three original rows instead.
        Assert.Equal(
            [("12", "Anna", 4), ("3", "Uncle Tom", 2)],
            workflow.CurrentAnalysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
    }
}
