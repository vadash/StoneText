using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The CharacterReview evidence and edit guards at the BookWorkflow seam over canned analysis
/// results: names alone never merge and refusals leave the review untouched; merged spans still
/// slice chapter text into samples; pronoun and gender-tag evidence agree or conflict
/// conservatively; explicit casting-preference overrides ride on top without rewriting the
/// evidence; and no review edit reruns analysis. Whole-row rename equality and repeated-merge
/// identity live in the real ReviewWorkflowTests proof.
/// </summary>
public sealed class CharacterReviewTests
{
    private const string Chapter1Body = "Tom spoke. \"Hello,\" said Tom. \"Hi,\" said Anna.";
    private const string Chapter2Body = "Anna left. \"Why?\" asked Tom.";

    // Canned normalized result.json content: two near-identically named clusters only a user
    // may combine, one row with passages in both chapters, and two further rows so a merge can
    // pool unanimous and disagreeing evidence. Span offsets include the 15-char "Ignored Heading"
    // prefix that EpubBuilder chapters contribute to the extracted text.
    private const string CannedJson = """
        {"characters":[
          {"character_id":"3","display_name":"Tom","passage_count":2,"aliases":["Tommy"],
           "samples":["\"Hello,\"","\"Why?\""],
           "spans":[{"spine_index":0,"char_start":26,"char_end":34},
                    {"spine_index":1,"char_start":26,"char_end":32}],
           "pronouns":{"he":1,"his":1}},
          {"character_id":"12","display_name":"Anna","passage_count":2,"aliases":["Annette"],
           "samples":["\"Hi,\""],
           "spans":[{"spine_index":0,"char_start":45,"char_end":50}],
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
    public void Gender_tags_supply_the_evidence_suggestion_and_its_source()
    {
        AnalysisResult analysis = AnalysisResult.FromJson("{\"characters\":[]}", "canned")
            .WithCharacters(
            [
                TagRow("tag-male", ("tag-male", "male")),
                TagRow("tag-female", ("tag-female", "female")),
                TagRow("tag-unknown", ("tag-unknown", "unknown")),
                TagRow("tag-missing"),
            ]);
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);

        // A single original's tag behaves like the offline single-original case: male and female
        // form the same two families as the pronoun rule, while unknown and a missing tag are
        // absent evidence and never suggest a family.
        CharacterReview male = rowsById["tag-male"];
        Assert.Equal(EvidenceStatus.Consistent, male.Evidence);
        Assert.Equal(CastingPreference.Male, male.Suggestion);
        Assert.Equal(CastingPreference.Male, male.Preference);
        Assert.Equal(PreferenceSource.GenderTag, male.PreferenceSource);

        CharacterReview female = rowsById["tag-female"];
        Assert.Equal(EvidenceStatus.Consistent, female.Evidence);
        Assert.Equal(CastingPreference.Female, female.Suggestion);
        Assert.Equal(CastingPreference.Female, female.Preference);
        Assert.Equal(PreferenceSource.GenderTag, female.PreferenceSource);

        CharacterReview unknown = rowsById["tag-unknown"];
        Assert.Equal(EvidenceStatus.Absent, unknown.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, unknown.Suggestion);
        Assert.Equal(PreferenceSource.None, unknown.PreferenceSource);

        CharacterReview missing = rowsById["tag-missing"];
        Assert.Equal(EvidenceStatus.Absent, missing.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, missing.Suggestion);
        Assert.Equal(PreferenceSource.None, missing.PreferenceSource);
    }

    [Fact]
    public void Merged_gender_tags_agree_or_conflict_and_merge_unions_every_original()
    {
        AnalysisResult direct = AnalysisResult.FromJson("{\"characters\":[]}", "canned")
            .WithCharacters(
            [
                TagRow("agree", ("3", "male"), ("12", "male")),
                TagRow("disagree", ("3", "male"), ("12", "female")),
                TagRow("unknown-disagrees", ("3", "female"), ("12", "unknown")),
                TagRow("all-unknown", ("3", "unknown"), ("12", "unknown")),
            ]);
        Dictionary<string, CharacterReview> rowsById = direct.Characters.ToDictionary(row => row.CharacterId);

        // Agreement across every original carries the family; any disagreement, including an
        // absent tag beside a family, conflicts to unrestricted.
        CharacterReview agree = rowsById["agree"];
        Assert.Equal(EvidenceStatus.Consistent, agree.Evidence);
        Assert.Equal(CastingPreference.Male, agree.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, agree.PreferenceSource);

        CharacterReview disagree = rowsById["disagree"];
        Assert.Equal(EvidenceStatus.Conflicting, disagree.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, disagree.Suggestion);
        Assert.Equal(PreferenceSource.None, disagree.PreferenceSource);

        CharacterReview unknownDisagrees = rowsById["unknown-disagrees"];
        Assert.Equal(EvidenceStatus.Conflicting, unknownDisagrees.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, unknownDisagrees.Suggestion);

        CharacterReview allUnknown = rowsById["all-unknown"];
        Assert.Equal(EvidenceStatus.Absent, allUnknown.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, allUnknown.Suggestion);

        // A manual merge unions each original's tag alongside its pronoun evidence.
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-tag-merge");
        BookWorkflow workflow = AnalyzedRowsWorkflow(
            caseDirectory,
            TagRow("3", ("3", "male")),
            TagRow("12", ("12", "male")),
            TagRow("15", ("15", "female")));
        workflow.MergeCharacters("3", "12");
        CharacterReview merged = Row(workflow, "3");
        Assert.Equal(["3", "12"], merged.OriginalIds);
        Assert.Equal(
            new Dictionary<string, string> { ["3"] = "male", ["12"] = "male" },
            merged.GenderTagByOriginalId);
        Assert.Equal(EvidenceStatus.Consistent, merged.Evidence);
        Assert.Equal(CastingPreference.Male, merged.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, merged.PreferenceSource);

        workflow.MergeCharacters("15", "3");
        CharacterReview conflicted = Row(workflow, "3");
        Assert.Equal(["3", "12", "15"], conflicted.OriginalIds);
        Assert.Equal(
            new Dictionary<string, string> { ["3"] = "male", ["12"] = "male", ["15"] = "female" },
            conflicted.GenderTagByOriginalId);
        Assert.Equal(EvidenceStatus.Conflicting, conflicted.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, conflicted.Suggestion);
        Assert.Equal(PreferenceSource.None, conflicted.PreferenceSource);
    }

    [Fact]
    public void Both_pronoun_and_tag_evidence_agreeing_on_a_family_are_consistent_and_an_override_wins()
    {
        CharacterReview conflicting = MixedEvidenceRow("both", "female", ("he", 2));
        CharacterReview agreeing = MixedEvidenceRow("agreeing", "male", ("he", 2));
        AnalysisResult analysis = AnalysisResult.FromJson("{\"characters\":[]}", "canned")
            .WithCharacters([conflicting, agreeing]);
        Dictionary<string, CharacterReview> rowsById = analysis.Characters.ToDictionary(row => row.CharacterId);

        CharacterReview disagrees = rowsById["both"];
        Assert.Equal(EvidenceStatus.Conflicting, disagrees.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, disagrees.Suggestion);
        Assert.Equal(PreferenceSource.None, disagrees.PreferenceSource);

        // Both kinds consistent on the same family merge into that family's suggestion.
        CharacterReview agreed = rowsById["agreeing"];
        Assert.Equal(EvidenceStatus.Consistent, agreed.Evidence);
        Assert.Equal(CastingPreference.Male, agreed.Suggestion);
        Assert.Equal(CastingPreference.Male, agreed.Preference);
        Assert.Equal(PreferenceSource.Pronouns, agreed.PreferenceSource);

        // An explicit override is still the user's choice and wins over the conflict.
        CharacterReview overridden = conflicting with
        {
            Overrides = new Dictionary<string, CastingPreference> { ["both"] = CastingPreference.Male },
        };
        Assert.Equal(CastingPreference.Male, overridden.Preference);
        Assert.Equal(PreferenceSource.User, overridden.PreferenceSource);
        Assert.Equal(EvidenceStatus.Conflicting, overridden.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, overridden.Suggestion);
    }

    [Fact]
    public void Review_edits_never_rerun_analysis_or_reset_the_import()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("canned-no-rerun");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        int analyzeRuns = 0;
        var workflow = BookWorkflowFixture.Analyzed(
            CannedEpub(caseDirectory),
            (job, cancellation, progress, _) =>
            {
                analyzeRuns++;
                File.WriteAllText(job.ResultFile, CannedJson);
                return AnalysisResult.FromJson(CannedJson, job.ResultFile);
            },
            dataRoot,
            () => "55555555-5555-5555-5555-555555555555",
            importerFactory: CannedImporter);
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
        var workflow = BookWorkflowFixture.Analyzed(
            CannedEpub(caseDirectory),
            (job, cancellation, progress, _) =>
            {
                File.WriteAllText(job.ResultFile, CannedJson);
                return AnalysisResult.FromJson(CannedJson, job.ResultFile);
            },
            dataRoot,
            () => "44444444-4444-4444-4444-444444444444",
            importerFactory: CannedImporter);
        return workflow;
    }

    private static Func<ICalibreImporter> CannedImporter => () => new ScriptedCalibreImporter(
        new ScriptedCalibreBook(
            "Ignored Heading" + Chapter1Body + "\n\nIgnored Heading" + Chapter2Body,
            [
                new(0, 0, "Ignored Heading" + Chapter1Body, "Ignored Heading"),
                new(1, "Ignored Heading".Length + Chapter1Body.Length + 2,
                    "Ignored Heading" + Chapter2Body, "Ignored Heading"),
            ]));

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

    private static CharacterReview TagRow(string characterId, params (string OriginalId, string Tag)[] tags) =>
        new(
            characterId,
            characterId,
            1,
            [],
            [],
            [],
            [characterId],
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            tags.ToDictionary(entry => entry.OriginalId, entry => entry.Tag),
            new Dictionary<string, CastingPreference>());

    private static CharacterReview MixedEvidenceRow(
        string characterId, string genderTag, params (string Surface, int Count)[] pronouns) =>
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
            new Dictionary<string, string> { [characterId] = genderTag },
            new Dictionary<string, CastingPreference>());

    private static BookWorkflow AnalyzedRowsWorkflow(string caseDirectory, params CharacterReview[] rows)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        const string emptyResult = "{\"characters\":[]}";
        return BookWorkflowFixture.Analyzed(
            CannedEpub(caseDirectory),
            (job, cancellation, progress, _) =>
            {
                File.WriteAllText(job.ResultFile, emptyResult);
                return AnalysisResult.FromJson(emptyResult, job.ResultFile).WithCharacters(rows);
            },
            dataRoot,
            () => "66666666-6666-6666-6666-666666666666");
    }
}
