using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The pure CharacterReview module at the BookWorkflow seam over canned analysis results: a
/// rename changes only the review row's display name; an explicit manual merge unites the
/// aliases, adds the dialogue-passage counts, and keeps every original identity; names alone
/// never merge and refusals leave the review untouched; merged spans still slice the chapter
/// text into samples; only he/him/his and she/her count as evidence, so every other surface is
/// ignored and never vetoes a suggestion; disagreeing evidence conflicts to unrestricted while
/// unanimous evidence carries; explicit casting-preference overrides ride on top and never
/// rewrite the evidence; and no review edit ever reruns the analysis. The real pipeline proof
/// stays in ReviewWorkflowTests.
/// </summary>
public sealed class CharacterReviewTests
{
    private const string Chapter1Body = "Tom spoke. \"Hello,\" said Tom. \"Hi,\" said Anna.";
    private const string Chapter2Body = "Anna left. \"Why?\" asked Tom.";

    // Canned normalized result.json content: two near-identically named clusters only a user
    // may combine, a rename target with passages in both chapters, and two further rows so a
    // merge can pool unanimous and disagreeing evidence. Span offsets include the 15-char
    // "Ignored Heading" prefix that EpubBuilder chapters contribute to the extracted text.
    private const string CannedJson = """
        {"characters":[
          {"character_id":"3","display_name":"Tom","passage_count":2,"aliases":["Tommy"],
           "samples":["\"Hello,\"","\"Why?\""],
           "spans":[{"spine_index":0,"source_href":"Text/ch01.xhtml","char_start":26,"char_end":34},
                    {"spine_index":1,"source_href":"Text/ch02.xhtml","char_start":26,"char_end":32}],
           "pronouns":{"he":1,"his":1}},
          {"character_id":"12","display_name":"Anna","passage_count":2,"aliases":["Annette"],
           "samples":["\"Hi,\""],
           "spans":[{"spine_index":0,"source_href":"Text/ch01.xhtml","char_start":45,"char_end":50}],
           "pronouns":{"she":3}},
          {"character_id":"15","display_name":"Annamary","passage_count":1,"aliases":["Mary Ann"],
           "samples":[],"spans":[],"pronouns":{}},
          {"character_id":"45","display_name":"Miles","passage_count":1,"aliases":[],"samples":[],"spans":[],
           "pronouns":{"him":2}},
          {"character_id":"50","display_name":"Jacob","passage_count":1,"aliases":[],"samples":[],"spans":[],
           "pronouns":{"He":1,"His":1}}
        ]}
        """;

    [Fact]
    public void Rename_changes_only_the_review_row_display_name()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-rename");
        BookWorkflow workflow = AnalyzedCannedWorkflow(caseDirectory);
        workflow.SetCastingPreference("3", CastingPreference.Female);
        CharacterReview tom = Row(workflow, "3");

        workflow.RenameCharacter("3", "Uncle Tom");

        CharacterReview renamed = Row(workflow, "3");
        // Whole-row equality: identity, aliases, count, samples, spans, evidence, suggestion,
        // and the override all stay while only the display name moves.
        Assert.Equal(tom with { DisplayName = "Uncle Tom" }, renamed);
        Assert.Equal(
            [("3", "Uncle Tom", 2), ("12", "Anna", 2), ("15", "Annamary", 1), ("45", "Miles", 1), ("50", "Jacob", 1)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
    }

    [Fact]
    public void Manual_merge_unites_aliases_counts_and_every_original_identity()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-merge");
        BookWorkflow workflow = AnalyzedCannedWorkflow(caseDirectory);
        AnalysisResult before = workflow.ReadSnapshot().Analysis!;
        // Equal counts break numerically (3 before 12), never lexicographically ("12" < "3").
        Assert.Equal(
            [("3", 2), ("12", 2), ("15", 1), ("45", 1), ("50", 1)],
            before.Characters.Select(character => (character.CharacterId, character.PassageCount)).ToArray());

        // Call order is irrelevant: the stable smaller identity survives.
        workflow.MergeCharacters("15", "12");

        Assert.Equal(
            [("12", 3), ("3", 2), ("45", 1), ("50", 1)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.PassageCount)).ToArray());
        CharacterReview merged = Row(workflow, "12");
        Assert.Equal(["12", "15"], merged.OriginalIds);
        Assert.Equal(["Annette", "Mary Ann"], merged.Aliases);
        Assert.Equal("Anna", merged.DisplayName);

        // Rows are immutable: the pre-edit analysis still carries its own rows, each listing
        // only its own identity.
        Assert.Equal(5, before.Characters.Count);
        Assert.Equal(["12"], before.Characters.Single(character => character.CharacterId == "12").OriginalIds);
        Assert.Equal(["15"], before.Characters.Single(character => character.CharacterId == "15").OriginalIds);

        // A repeated merge keeps every original identity and the full alias union.
        workflow.MergeCharacters("3", "12");
        Assert.Equal(
            [("3", 5), ("45", 1), ("50", 1)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.PassageCount)).ToArray());
        CharacterReview repeated = Row(workflow, "3");
        Assert.Equal(["3", "12", "15"], repeated.OriginalIds);
        Assert.Equal(["Tommy", "Annette", "Mary Ann"], repeated.Aliases);
    }

    [Fact]
    public void Near_identical_names_stay_separate_and_merge_refusals_leave_the_review_untouched()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-no-auto-merge");
        BookWorkflow workflow = AnalyzedCannedWorkflow(caseDirectory);
        (string, string, string)[] separate =
        [
            ("3", "Tom", "Tommy"),
            ("12", "Anna", "Annette"),
            ("15", "Annamary", "Mary Ann"),
            ("45", "Miles", ""),
            ("50", "Jacob", ""),
        ];
        Assert.Equal(separate, workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
            (character.CharacterId, character.DisplayName, string.Join("|", character.Aliases))).ToArray());

        // Narrator and unknown-speaker markers are not review rows, an unknown id is no merge
        // target, and a manual merge needs two or more distinct review characters. Every
        // refusal throws and leaves the review state unchanged.
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("None", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("narrator", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("999", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters("3", "3"));
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters());
        Assert.Throws<ArgumentException>(() => workflow.MergeCharacters(null));
        Assert.Equal(separate, workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
            (character.CharacterId, character.DisplayName, string.Join("|", character.Aliases))).ToArray());
    }

    [Fact]
    public void Merged_spans_still_reconstruct_the_chapter_text_samples()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-merge-spans");
        BookWorkflow workflow = AnalyzedCannedWorkflow(caseDirectory);

        workflow.MergeCharacters("3", "12");
        CharacterReview merged = Row(workflow, "3");

        // Each merged span slices its chapter's in-memory text back to a known sample: the
        // mapping property, proven against the chapter bodies, not echoed fixture text.
        Assert.Equal(
            [(0, "\"Hello,\""), (1, "\"Why?\""), (0, "\"Hi,\"")],
            merged.Spans.Select(span => (span.SpineIndex, SpanText(workflow, span))).ToArray());
        // Both included chapters still contribute to the merged review row.
        Assert.Equal(
            [2, 1],
            workflow.ReadSnapshot().Import!.IncludedChapters.Select(chapter =>
                merged.Spans.Count(span => span.SpineIndex == chapter.SpineIndex)).ToArray());
    }

    [Fact]
    public void Pronoun_surfaces_classify_conservatively_into_the_evidence_suggestion()
    {
        (string CharacterId, (string Surface, int Count)[] Pronouns, EvidenceStatus Status, CastingPreference Suggestion)[] cases =
        [
            ("he-his", [("he", 1), ("his", 1)], EvidenceStatus.Consistent, CastingPreference.Male),
            ("she-her", [("she", 2), ("her", 1)], EvidenceStatus.Consistent, CastingPreference.Female),
            ("him-only", [("him", 2)], EvidenceStatus.Consistent, CastingPreference.Male),
            ("hers-only", [("hers", 2)], EvidenceStatus.Absent, CastingPreference.Unrestricted),
            ("mixed-case-he", [("He", 1), ("His", 1)], EvidenceStatus.Consistent, CastingPreference.Male),
            ("mixed-case-she", [("She", 1), ("Her", 1)], EvidenceStatus.Consistent, CastingPreference.Female),
            ("they-it", [("they", 2), ("it", 1)], EvidenceStatus.Absent, CastingPreference.Unrestricted),
            ("he-they", [("he", 2), ("they", 1)], EvidenceStatus.Consistent, CastingPreference.Male),
            ("he-you", [("he", 2), ("you", 1)], EvidenceStatus.Consistent, CastingPreference.Male),
            ("she-me-himself", [("she", 2), ("me", 1), ("himself", 1)], EvidenceStatus.Consistent, CastingPreference.Female),
            ("you-only", [("you", 3)], EvidenceStatus.Absent, CastingPreference.Unrestricted),
            ("they-reflexives-only", [("they", 2), ("themselves", 1), ("itself", 1)], EvidenceStatus.Absent, CastingPreference.Unrestricted),
            ("tied", [("he", 2), ("she", 2)], EvidenceStatus.Tied, CastingPreference.Unrestricted),
            ("non-tied-mixed", [("he", 10), ("she", 1)], EvidenceStatus.Conflicting, CastingPreference.Unrestricted),
            ("absent", [], EvidenceStatus.Absent, CastingPreference.Unrestricted),
            ("zero-counts", [("he", 0), ("she", 0)], EvidenceStatus.Absent, CastingPreference.Unrestricted),
        ];
        AnalysisResult analysis = AnalysisResult.FromJson("{\"characters\":[]}", "canned")
            .WithCharacters(cases.Select(@case => EvidenceRow(@case.CharacterId, @case.Pronouns)));

        // Counts decide presence only, never confidence. Only he/him/his and she/her count as
        // evidence; every other surface is ignored, so it neither sets a family nor vetoes one.
        // Families match the raw source case, so a capitalized surface still carries its family.
        // Evidence derives from the recorded pronoun surfaces alone. Ranking is not the behavior
        // here, so the rows are read back by identity.
        Assert.Equal(cases.Length, analysis.Characters.Count);
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);
        foreach ((string characterId, _, EvidenceStatus status, CastingPreference suggestion) in cases)
        {
            CharacterReview row = rowsById[characterId];
            Assert.Equal(status, row.Evidence);
            Assert.Equal(suggestion, row.Suggestion);
            Assert.Equal(suggestion, row.Preference);
        }
    }

    [Fact]
    public void Disagreeing_evidence_conflicts_to_unrestricted_and_unanimous_evidence_carries()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-merge-evidence");
        BookWorkflow workflow = AnalyzedCannedWorkflow(caseDirectory);
        Assert.Equal(CastingPreference.Male, Row(workflow, "3").Suggestion);
        Assert.Equal(CastingPreference.Female, Row(workflow, "12").Suggestion);

        // Pooled surfaces would favor she (3 vs 2), but counts are never confidence: the
        // disagreeing suggestions conflict to a conservative unrestricted row.
        workflow.MergeCharacters("3", "12");
        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(EvidenceStatus.Conflicting, merged.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, merged.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, merged.Preference);
        Assert.Empty(merged.Overrides);
        Assert.Equal(["3", "12"], merged.OriginalIds);
        Assert.Equal(
            new Dictionary<string, int> { ["he"] = 1, ["his"] = 1 },
            merged.PronounsByOriginalId["3"]);
        Assert.Equal(new Dictionary<string, int> { ["she"] = 3 }, merged.PronounsByOriginalId["12"]);

        // Unanimous male evidence carries through the merge as one agreed suggestion.
        workflow.MergeCharacters("50", "45");
        CharacterReview agreed = Row(workflow, "45");
        Assert.Equal(EvidenceStatus.Consistent, agreed.Evidence);
        Assert.Equal(CastingPreference.Male, agreed.Suggestion);
        Assert.Equal(CastingPreference.Male, agreed.Preference);
        Assert.Empty(agreed.Overrides);
        Assert.Equal(["45", "50"], agreed.OriginalIds);
    }

    [Fact]
    public void Casting_preference_override_lifecycle_wins_carries_replaces_clears_and_refuses()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-override-lifecycle");
        BookWorkflow workflow = AnalyzedCannedWorkflow(caseDirectory);

        // An explicit override wins over the evidence suggestion, and a rename keeps it.
        workflow.SetCastingPreference("3", CastingPreference.Female);
        Assert.Equal(CastingPreference.Female, Row(workflow, "3").Preference);
        Assert.Equal(CastingPreference.Male, Row(workflow, "3").Suggestion);
        workflow.RenameCharacter("3", "Uncle Tom");
        Assert.Equal(CastingPreference.Female, Row(workflow, "3").Preference);
        Assert.Equal("Uncle Tom", Row(workflow, "3").DisplayName);

        // Identical overrides across merged originals agree and carry into the merged row.
        workflow.SetCastingPreference("45", CastingPreference.Female);
        workflow.SetCastingPreference("50", CastingPreference.Female);
        workflow.MergeCharacters("50", "45");
        CharacterReview agreed = Row(workflow, "45");
        Assert.Equal(2, agreed.Overrides.Count);
        Assert.Equal(CastingPreference.Female, agreed.Preference);
        Assert.Equal(CastingPreference.Male, agreed.Suggestion);

        // Setting on the merged row replaces the whole row: the inherited member override
        // goes instead of hiding behind the survivor's id.
        workflow.SetCastingPreference("45", CastingPreference.Unrestricted);
        CharacterReview replaced = Row(workflow, "45");
        Assert.Equal(
            [("45", CastingPreference.Unrestricted)],
            replaced.Overrides.Select(entry => (entry.Key, entry.Value)).ToArray());
        Assert.Equal(CastingPreference.Unrestricted, replaced.Preference);

        // Clearing returns the row to its own evidence suggestion.
        workflow.SetCastingPreference("45", null);
        CharacterReview cleared = Row(workflow, "45");
        Assert.Empty(cleared.Overrides);
        Assert.Equal(CastingPreference.Male, cleared.Preference);
        Assert.Equal(CastingPreference.Male, cleared.Suggestion);
        Assert.Equal(EvidenceStatus.Consistent, cleared.Evidence);

        // Distinct overrides collide conservatively to unrestricted while both stay recorded;
        // the members' evidence already disagrees, so the suggestion is unrestricted too.
        workflow.SetCastingPreference("12", CastingPreference.Female);
        workflow.SetCastingPreference("15", CastingPreference.Male);
        workflow.MergeCharacters("15", "12");
        CharacterReview collision = Row(workflow, "12");
        Assert.Equal(
            [("12", CastingPreference.Female), ("15", CastingPreference.Male)],
            collision.Overrides.Select(entry => (entry.Key, entry.Value)).ToArray());
        Assert.Equal(EvidenceStatus.Conflicting, collision.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, collision.Suggestion);
        Assert.Equal(CastingPreference.Unrestricted, collision.Preference);

        // Unknown ids are refused and leave the review state untouched.
        Assert.Throws<ArgumentException>(() => workflow.SetCastingPreference("999", CastingPreference.Male));
        Assert.Throws<ArgumentException>(() => workflow.SetCastingPreference("None", null));
        Assert.Throws<ArgumentException>(() => workflow.SetCastingPreference("narrator", CastingPreference.Unrestricted));
        Assert.Equal(
            [("12", "Anna", 3), ("3", "Uncle Tom", 2), ("45", "Miles", 2)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
        Assert.Equal(CastingPreference.Male, Row(workflow, "45").Preference);
    }

    [Fact]
    public void Preference_source_names_the_evidence_or_the_user_choice_and_reset_restores_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-preference-source");
        BookWorkflow workflow = AnalyzedCannedWorkflow(caseDirectory);

        // A row with an evidence family starts on that family, sourced from the pronouns.
        CharacterReview fromEvidence = Row(workflow, "3");
        Assert.Equal(CastingPreference.Male, fromEvidence.Preference);
        Assert.Equal(PreferenceSource.Pronouns, fromEvidence.PreferenceSource);

        // An explicit choice is the user's, and it never rewrites the evidence suggestion.
        workflow.SetCastingPreference("3", CastingPreference.Female);
        CharacterReview chosen = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, chosen.Preference);
        Assert.Equal(PreferenceSource.User, chosen.PreferenceSource);
        Assert.Equal(CastingPreference.Male, chosen.Suggestion);

        // Clearing the choice hands the row back to its evidence.
        workflow.SetCastingPreference("3", null);
        CharacterReview cleared = Row(workflow, "3");
        Assert.Equal(CastingPreference.Male, cleared.Preference);
        Assert.Equal(PreferenceSource.Pronouns, cleared.PreferenceSource);

        // Neither evidence nor choice: the row carries no source mark.
        CharacterReview noEvidence = Row(workflow, "15");
        Assert.Equal(CastingPreference.Unrestricted, noEvidence.Preference);
        Assert.Equal(PreferenceSource.None, noEvidence.PreferenceSource);

        // An explicit unrestricted choice is still the user's, and clearing it removes the mark.
        workflow.SetCastingPreference("15", CastingPreference.Unrestricted);
        Assert.Equal(PreferenceSource.User, Row(workflow, "15").PreferenceSource);
        workflow.SetCastingPreference("15", null);
        CharacterReview restored = Row(workflow, "15");
        Assert.Equal(CastingPreference.Unrestricted, restored.Preference);
        Assert.Equal(PreferenceSource.None, restored.PreferenceSource);
    }

    [Fact]
    public void Review_edits_never_rerun_analysis_or_reset_the_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-no-rerun");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        int analyzeRuns = 0;
        var workflow = new BookWorkflow(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (job, cancellation, progress) =>
            {
                analyzeRuns++;
                File.WriteAllText(job.ResultFile, CannedJson);
                return AnalysisResult.FromJson(CannedJson, job.ResultFile);
            });
        workflow.Import(CannedEpub(caseDirectory));
        workflow.Analyze();
        ImportResult import = workflow.ReadSnapshot().Import!;
        string resultFile = import.Tree.Analysis.ResultFile;
        string resultBefore = File.ReadAllText(resultFile);

        workflow.RenameCharacter("3", "Uncle Tom");
        workflow.MergeCharacters("12", "15");
        workflow.SetCastingPreference("3", CastingPreference.Female);

        Assert.Equal(1, analyzeRuns);
        Assert.True(workflow.ReadSnapshot().AnalysisAttempted);
        Assert.Same(import, workflow.ReadSnapshot().Import);
        Assert.Equal(resultBefore, File.ReadAllText(resultFile));
        // All three edits persist in one review; a rerun would restore the five original rows.
        Assert.Equal(
            [("12", "Anna", 3), ("3", "Uncle Tom", 2), ("45", "Miles", 1), ("50", "Jacob", 1)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
        Assert.Equal(["12", "15"], Row(workflow, "12").OriginalIds);
        Assert.Equal(CastingPreference.Female, Row(workflow, "3").Preference);
    }

    private static BookWorkflow AnalyzedCannedWorkflow(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "44444444-4444-4444-4444-444444444444",
            (job, cancellation, progress) =>
            {
                File.WriteAllText(job.ResultFile, CannedJson);
                return AnalysisResult.FromJson(CannedJson, job.ResultFile);
            });
        workflow.Import(CannedEpub(caseDirectory));
        workflow.Analyze();
        return workflow;
    }

    private static string CannedEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", Chapter1Body)
            .AddChapter("Text/ch02.xhtml", Chapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "canned.epub");
    }

    private static CharacterReview Row(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Analysis!.Characters.Single(character => character.CharacterId == characterId);

    private static string SpanText(BookWorkflow workflow, SourceSpan span) =>
        workflow.ReadSnapshot().Import!.IncludedChapters
            .Single(chapter => chapter.SpineIndex == span.SpineIndex)
            .Text[span.CharStart..span.CharEnd];

    private static CharacterReview EvidenceRow(string characterId, params (string Surface, int Count)[] pronouns) =>
        new(
            characterId,
            characterId,
            1,
            [],
            [],
            [],
            [characterId],
            new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                [characterId] = pronouns.ToDictionary(entry => entry.Surface, entry => entry.Count),
            },
            new Dictionary<string, CastingPreference>());
}
