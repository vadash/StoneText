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
/// sums the members' already-mapped dialogue-passage counts without recounting them, and keeps
/// every original identity and source span;
/// ranking stays count-descending with the numeric identity tie-break; near-identical names
/// and narrator/unknown roles never merge on their own; no edit ever reruns the analysis.
/// Referential pronoun evidence surfaces as a per-row suggestion with an evidence status;
/// explicit casting-preference overrides ride on top without ever rewriting that evidence.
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

    // A second canned BookNLP output over the same EPUB text and quotation offsets, carrying
    // every evidence category: consistent he/him/his and she/her rows, an absent row, a tied
    // and a non-tied mixed row, other-pronoun rows (they/it, he+they, hers-only), a second
    // male row so unanimous suggestions can merge, and mixed-case source-case rows (He/His,
    // She/Her, He+They) proving the families match raw surfaces without recasing them.
    private const string EvidenceFixtureDirectory = "booknlp_output_evidence";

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
        AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress,
        string fixtureDirectory = "booknlp_output_merge")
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
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", fixtureDirectory),
            ResultFile = job.ResultFile,
            ModelsRoot = job.WorkRoot,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    private static BookWorkflow AnalyzedMergeWorkflow(
        string caseDirectory, string fixtureDirectory = "booknlp_output_merge")
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "44444444-4444-4444-4444-444444444444",
            (job, cancellation, progress) => FixtureAnalyze(job, cancellation, progress, fixtureDirectory));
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

    [Fact]
    public void Disagreeing_merge_suggestion_stays_conflicting_unrestricted_despite_evidence_majority()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-conflict");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);
        Assert.Equal(CastingPreference.Male, Row(workflow, "3").Suggestion);
        Assert.Equal(CastingPreference.Female, Row(workflow, "12").Suggestion);

        // Pooled evidence would favor she (2 vs 1), but counts are never confidence: the
        // disagreeing suggestions merge to a conflicting, unrestricted suggestion.
        workflow.MergeCharacters("3", "12");

        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(EvidenceStatus.Conflicting, merged.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, merged.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, merged.Preference);
        Assert.Empty(merged.Overrides);
        Assert.Equal(["3", "12"], merged.OriginalIds);
        // Raw per-original referential evidence stays readable for the later freeze.
        Assert.Equal(2, merged.PronounsByOriginalId.Count);
        Assert.Equal(1, merged.PronounsByOriginalId["3"]["he"]);
        Assert.Equal(2, merged.PronounsByOriginalId["12"]["she"]);
    }

    [Fact]
    public void Repeated_merge_keeps_conflicting_unrestricted_and_flattens_raw_evidence()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-conflict-repeat");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);

        // A female-suggested and an evidence-absent row already disagree, so their merge is
        // conflicting rather than a silent relaxation to the absent row's unrestricted.
        workflow.MergeCharacters("12", "15");
        CharacterReview firstMerge = Row(workflow, "12");
        Assert.Equal(EvidenceStatus.Conflicting, firstMerge.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, firstMerge.Suggestion);

        // A further merge keeps the conflict; the surviving row never overwrites it.
        workflow.MergeCharacters("3", "12");

        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(EvidenceStatus.Conflicting, merged.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, merged.Preference);
        Assert.Equal(["3", "12", "15"], merged.OriginalIds);
        Assert.Equal(3, merged.PronounsByOriginalId.Count);
        Assert.Equal(1, merged.PronounsByOriginalId["3"]["he"]);
        Assert.Equal(2, merged.PronounsByOriginalId["12"]["she"]);
        Assert.Empty(merged.PronounsByOriginalId["15"]);
    }

    [Fact]
    public void Explicit_override_survives_rename_and_conflicting_merge_without_reanalysis()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-override-survive");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        int runs = 0;
        var workflow = new BookWorkflow(dataRoot, () => "66666666-6666-6666-6666-666666666666",
            (job, cancellation, progress) =>
            {
                runs++;
                return FixtureAnalyze(job, cancellation, progress);
            });
        workflow.Import(MergeEpub(caseDirectory));
        workflow.Analyze();

        workflow.SetCastingPreference("3", CastingPreference.Female);
        workflow.RenameCharacter("3", "Uncle Tom");
        CharacterReview renamed = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, renamed.Preference);
        Assert.Equal(CastingPreference.Male, renamed.Suggestion);

        workflow.MergeCharacters("3", "12");

        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, merged.Preference);
        // Evidence and its suggestion stay intact under the override, so effective preference
        // and explicit override remain distinguishable user-visible state.
        Assert.Equal(EvidenceStatus.Conflicting, merged.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, merged.Suggestion);
        Assert.Equal(CastingPreference.Female, merged.Overrides["3"]);
        Assert.Single(merged.Overrides);
        Assert.Equal("Uncle Tom", merged.DisplayName);
        Assert.Equal(1, runs);
    }

    [Fact]
    public void Unanimous_suggestions_merge_into_one_agreed_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-agreed-merge");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        workflow.MergeCharacters("3", "45");

        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(EvidenceStatus.Consistent, merged.Evidence);
        Assert.Equal(CastingPreference.Male, merged.Suggestion);
        Assert.Equal(CastingPreference.Male, merged.Preference);
        Assert.Empty(merged.Overrides);
        Assert.Equal(["3", "45"], merged.OriginalIds);
        Assert.Equal(2, merged.PronounsByOriginalId.Count);
        Assert.Equal(1, merged.PronounsByOriginalId["45"]["him"]);
    }

    [Fact]
    public void Identical_overrides_on_every_member_survive_the_merge()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-override-equal");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        workflow.SetCastingPreference("3", CastingPreference.Female);
        workflow.SetCastingPreference("45", CastingPreference.Female);
        workflow.MergeCharacters("3", "45");

        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, merged.Preference);
        // The agreed male suggestion stays visible beneath the identical explicit overrides.
        Assert.Equal(CastingPreference.Male, merged.Suggestion);
        Assert.Equal(EvidenceStatus.Consistent, merged.Evidence);
        Assert.Equal(2, merged.Overrides.Count);
        Assert.Equal(CastingPreference.Female, merged.Overrides["3"]);
        Assert.Equal(CastingPreference.Female, merged.Overrides["45"]);
    }

    [Fact]
    public void Distinct_override_collision_stays_conservative_unrestricted_and_records_both_values()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-override-collision");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        workflow.SetCastingPreference("3", CastingPreference.Male);
        workflow.SetCastingPreference("45", CastingPreference.Female);
        workflow.MergeCharacters("3", "45");

        CharacterReview merged = Row(workflow, "3");
        // A collision never silently pins one value: the agreed suggestion survives as the
        // suggestion while the effective preference falls back to unrestricted.
        Assert.Equal(CastingPreference.Male, merged.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, merged.Preference);
        Assert.Equal(2, merged.Overrides.Count);
        Assert.Equal(CastingPreference.Male, merged.Overrides["3"]);
        Assert.Equal(CastingPreference.Female, merged.Overrides["45"]);

        // Clearing the row is the same whole-row decision as setting: every active override
        // goes, including the inherited member override, so the retained evidence speaks again.
        workflow.SetCastingPreference("3", null);
        CharacterReview cleared = Row(workflow, "3");
        Assert.Empty(cleared.Overrides);
        Assert.Equal(CastingPreference.Male, cleared.Preference);
        Assert.Equal(CastingPreference.Male, cleared.Suggestion);
        Assert.Equal(EvidenceStatus.Consistent, cleared.Evidence);
    }

    [Fact]
    public void Clearing_a_merged_row_clears_inherited_member_overrides_too()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-inherited-clear");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        // A member's override rides into the merge as inherited row state and decides the
        // merged row on its own: the unanimous male suggestion is masked while it stands.
        workflow.SetCastingPreference("45", CastingPreference.Female);
        workflow.MergeCharacters("3", "45");
        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, merged.Preference);
        Assert.Equal(CastingPreference.Female, merged.Overrides["45"]);
        Assert.Single(merged.Overrides);

        // Clearing the surviving row removes the inherited member override as well, so the
        // raw evidence and its suggestion decide again; membership and evidence stay intact.
        workflow.SetCastingPreference("3", null);
        CharacterReview cleared = Row(workflow, "3");
        Assert.Empty(cleared.Overrides);
        Assert.Equal(CastingPreference.Male, cleared.Preference);
        Assert.Equal(CastingPreference.Male, cleared.Suggestion);
        Assert.Equal(EvidenceStatus.Consistent, cleared.Evidence);
        Assert.Equal(["3", "45"], cleared.OriginalIds);
        Assert.Equal(2, cleared.PronounsByOriginalId.Count);
        Assert.Equal(1, cleared.PronounsByOriginalId["45"]["him"]);
    }

    [Fact]
    public void Mixed_case_pronoun_surfaces_classify_as_their_families_not_other()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-mixed-case-evidence");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        // The worker emits pronoun surfaces in raw source case; a capitalized surface still
        // carries its family instead of degrading the row to other-pronoun evidence.
        CharacterReview male = Row(workflow, "50");
        Assert.Equal(EvidenceStatus.Consistent, male.Evidence);
        Assert.Equal(CastingPreference.Male, male.Suggestion);
        Assert.Equal(CastingPreference.Male, male.Preference);

        CharacterReview female = Row(workflow, "55");
        Assert.Equal(EvidenceStatus.Consistent, female.Evidence);
        Assert.Equal(CastingPreference.Female, female.Suggestion);
        Assert.Equal(CastingPreference.Female, female.Preference);

        // Mixed-case other surfaces stay outside the binary families, and the raw surfaces
        // are kept exactly as the worker recorded them, never copied to a normalized casing.
        CharacterReview other = Row(workflow, "60");
        Assert.Equal(EvidenceStatus.Other, other.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, other.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, other.Preference);
        Assert.Equal(
            ["He", "They"],
            other.PronounsByOriginalId["60"].Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Equal(1, other.PronounsByOriginalId["60"]["He"]);
        Assert.Equal(1, other.PronounsByOriginalId["60"]["They"]);
    }

    [Fact]
    public void Preference_set_on_a_merged_row_replaces_the_collision_and_clears_again()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-merged-override");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        workflow.SetCastingPreference("3", CastingPreference.Male);
        workflow.SetCastingPreference("12", CastingPreference.Female);
        workflow.MergeCharacters("3", "12");

        // Setting a preference on the merged row is a deliberate whole-row choice: it replaces
        // the colliding member overrides instead of editing only the surviving id, so the same
        // set stays clearable and clearing falls back to the row's own suggestion rather than
        // resurrecting a member's old override. The members' evidence disagrees (male "3",
        // female "12"), so that fallback suggestion is unrestricted and a resurrected member
        // override could never masquerade as it.
        workflow.SetCastingPreference("3", CastingPreference.Female);
        CharacterReview decided = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, decided.Preference);
        Assert.Equal(CastingPreference.Female, decided.Overrides["3"]);
        Assert.Single(decided.Overrides);

        workflow.SetCastingPreference("3", null);
        CharacterReview cleared = Row(workflow, "3");
        Assert.Equal(CastingPreference.Unrestricted, cleared.Preference);
        Assert.Equal(CastingPreference.Unrestricted, cleared.Suggestion);
        Assert.Equal(EvidenceStatus.Conflicting, cleared.Evidence);
        Assert.Empty(cleared.Overrides);
    }

    [Fact]
    public void Explicit_override_replaces_and_clears_back_to_the_evidence_suggestion()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-override-clear");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        // An explicit unrestricted override is user state, not the absence of one: it differs
        // from the row's own male suggestion while it stands.
        workflow.SetCastingPreference("3", CastingPreference.Unrestricted);
        CharacterReview forced = Row(workflow, "3");
        Assert.Equal(CastingPreference.Unrestricted, forced.Preference);
        Assert.Equal(CastingPreference.Male, forced.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, forced.Overrides["3"]);

        workflow.SetCastingPreference("3", CastingPreference.Female);
        CharacterReview replaced = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, replaced.Preference);
        Assert.Equal(CastingPreference.Female, replaced.Overrides["3"]);

        workflow.SetCastingPreference("3", null);
        CharacterReview cleared = Row(workflow, "3");
        Assert.Equal(CastingPreference.Male, cleared.Preference);
        Assert.Equal(CastingPreference.Male, cleared.Suggestion);
        Assert.Empty(cleared.Overrides);
    }

    [Fact]
    public void Casting_preference_refusals_leave_the_review_state_untouched()
    {
        string bareDirectory = WorkPaths.NewCaseDirectory("preference-refusal-bare");
        string bareDataRoot = Path.Combine(bareDirectory, "data");
        Directory.CreateDirectory(bareDataRoot);
        var bare = new BookWorkflow(bareDataRoot, () => "77777777-7777-7777-7777-777777777777",
            (job, cancellation, progress) => FixtureAnalyze(job, cancellation, progress));
        Assert.Throws<ArgumentException>(() => bare.SetCastingPreference("3", CastingPreference.Male));

        string caseDirectory = WorkPaths.NewCaseDirectory("preference-refusal");
        var workflow = AnalyzedMergeWorkflow(caseDirectory);
        Assert.Throws<ArgumentException>(() => workflow.SetCastingPreference("999", CastingPreference.Male));
        Assert.Throws<ArgumentException>(() => workflow.SetCastingPreference("None", null));
        Assert.Throws<ArgumentException>(() => workflow.SetCastingPreference("narrator", CastingPreference.Unrestricted));

        Assert.Equal(
            ["3", "12", "15"],
            workflow.CurrentAnalysis!.Characters.Select(character => character.CharacterId).ToArray());
        Assert.All(workflow.CurrentAnalysis.Characters, character => Assert.Empty(character.Overrides));
    }

    [Fact]
    public void Binary_pronoun_families_suggest_male_and_female_and_absence_suggests_unrestricted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-binary-evidence");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        CharacterReview male = Row(workflow, "3");
        Assert.Equal(EvidenceStatus.Consistent, male.Evidence);
        Assert.Equal(CastingPreference.Male, male.Suggestion);
        Assert.Equal(CastingPreference.Male, male.Preference);
        Assert.Equal(1, male.PronounsByOriginalId["3"]["he"]);
        Assert.Equal(1, male.PronounsByOriginalId["3"]["his"]);

        // him alone is male evidence too.
        CharacterReview him = Row(workflow, "45");
        Assert.Equal(EvidenceStatus.Consistent, him.Evidence);
        Assert.Equal(CastingPreference.Male, him.Suggestion);

        CharacterReview female = Row(workflow, "12");
        Assert.Equal(EvidenceStatus.Consistent, female.Evidence);
        Assert.Equal(CastingPreference.Female, female.Suggestion);

        // Absent evidence stays unrestricted, and the ignored g classifier never fabricates a
        // family suggestion.
        CharacterReview absent = Row(workflow, "15");
        Assert.Equal(EvidenceStatus.Absent, absent.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, absent.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, absent.Preference);
        Assert.Empty(absent.PronounsByOriginalId["15"]);
    }

    [Fact]
    public void Tied_pronoun_counts_suggest_unrestricted()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-tied-evidence");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        CharacterReview tied = Row(workflow, "20");
        Assert.Equal(EvidenceStatus.Tied, tied.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, tied.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, tied.Preference);
        Assert.Equal(2, tied.PronounsByOriginalId["20"]["he"]);
        Assert.Equal(2, tied.PronounsByOriginalId["20"]["she"]);
    }

    [Fact]
    public void Mixed_pronoun_majority_is_conflicting_evidence_not_confidence()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-majority-evidence");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        CharacterReview majority = Row(workflow, "25");
        Assert.Equal(EvidenceStatus.Conflicting, majority.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, majority.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, majority.Preference);
        Assert.Equal(10, majority.PronounsByOriginalId["25"]["he"]);
        Assert.Equal(1, majority.PronounsByOriginalId["25"]["she"]);
    }

    [Fact]
    public void Other_pronouns_including_hers_never_suggest_a_binary_family()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preference-other-evidence");
        var workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        CharacterReview other = Row(workflow, "30");
        Assert.Equal(EvidenceStatus.Other, other.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, other.Suggestion);

        // A recognized majority contaminated by an other-category pronoun stays conservative.
        CharacterReview mixedOther = Row(workflow, "35");
        Assert.Equal(EvidenceStatus.Other, mixedOther.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, mixedOther.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, mixedOther.Preference);

        // hers is not female evidence, and the ignored g classifier changes nothing.
        CharacterReview hers = Row(workflow, "40");
        Assert.Equal(EvidenceStatus.Other, hers.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, hers.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, hers.Preference);
        Assert.Equal(2, hers.PronounsByOriginalId["40"]["hers"]);
    }
}
