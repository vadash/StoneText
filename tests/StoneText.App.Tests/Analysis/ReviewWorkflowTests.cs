using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The kept real-pipeline review proof: a real attribution_worker.py process runs the
/// production normalizer over canned BookNLP output and the full chain — protocol framing,
/// raw surfaces, normalization, pronoun classification, ranking — lands in the ranked review
/// at the BookWorkflow seam. One test drives rename, manual merge, and casting-preference
/// edits round-trip on a real analyzed book; one proves every evidence suggestion end to end.
/// The pure derivation contracts live in CharacterReviewTests without any worker process.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class ReviewWorkflowTests
{
    private static readonly string[] HeHis = ["He", "His"];

    private static readonly string[] HeThey = ["He", "They"];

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
            WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", fixtureDirectory),
            ResultFile = job.ResultFile,
            ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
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
        workflow.ReadSnapshot().Analysis!.Characters.Single(character => character.CharacterId == characterId);

    [Fact]
    public void Review_edits_round_trip_on_a_real_analyzed_book()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-round-trip");
        BookWorkflow workflow = AnalyzedMergeWorkflow(caseDirectory);

        workflow.RenameCharacter("3", "Uncle Tom");
        workflow.MergeCharacters("12", "15");
        workflow.SetCastingPreference("3", CastingPreference.Female);

        // The three edits land in one ranked review: the merged row outranks the renamed row
        // on the summed count, keeps every original identity and the alias union, and the
        // disagreeing evidence (she against the absent row) conflicts to unrestricted while
        // the explicit override still decides the effective preference.
        Assert.Equal(
            [("12", "Anna", 4), ("3", "Uncle Tom", 2)],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
        CharacterReview merged = Row(workflow, "12");
        Assert.Equal(["12", "15"], merged.OriginalIds);
        Assert.Equal(["Annette", "Mary Ann"], merged.Aliases);
        Assert.Equal(EvidenceStatus.Conflicting, merged.Evidence);
        Assert.Equal(CastingPreference.Unrestricted, merged.Preference);
        CharacterReview renamed = Row(workflow, "3");
        Assert.Equal(CastingPreference.Female, renamed.Preference);
        Assert.Equal(CastingPreference.Male, renamed.Suggestion);
        Assert.Equal(
            [("3", CastingPreference.Female)],
            renamed.Overrides.Select(entry => (entry.Key, entry.Value)).ToArray());
    }

    [Fact]
    public void Evidence_suggestions_rank_through_the_real_pipeline()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("review-evidence-pipeline");
        BookWorkflow workflow = AnalyzedMergeWorkflow(caseDirectory, EvidenceFixtureDirectory);

        // Raw BookNLP output through the real worker: normalization, pronoun surfaces, and
        // conservative classification land in the ranked review. Counts descend with the
        // numeric identity tie-break; every evidence category classifies as derived.
        Assert.Equal(
            [
                ("3", "Tom", 2, EvidenceStatus.Consistent, CastingPreference.Male),
                ("12", "Anna", 2, EvidenceStatus.Consistent, CastingPreference.Female),
                ("15", "Annamary", 2, EvidenceStatus.Absent, CastingPreference.Unrestricted),
                ("20", "Rowan", 1, EvidenceStatus.Tied, CastingPreference.Unrestricted),
                ("25", "Casey", 1, EvidenceStatus.Conflicting, CastingPreference.Unrestricted),
                ("30", "Ari", 1, EvidenceStatus.Other, CastingPreference.Unrestricted),
                ("35", "Blake", 1, EvidenceStatus.Other, CastingPreference.Unrestricted),
                ("40", "Sasha", 1, EvidenceStatus.Other, CastingPreference.Unrestricted),
                ("45", "Miles", 1, EvidenceStatus.Consistent, CastingPreference.Male),
                ("50", "Jacob", 1, EvidenceStatus.Consistent, CastingPreference.Male),
                ("55", "Elena", 1, EvidenceStatus.Consistent, CastingPreference.Female),
                ("60", "Robin", 1, EvidenceStatus.Other, CastingPreference.Unrestricted),
            ],
            workflow.ReadSnapshot().Analysis!.Characters.Select(character =>
                (character.CharacterId, character.DisplayName, character.PassageCount,
                    character.Evidence, character.Suggestion)).ToArray());
        // Mixed-case surfaces keep the worker's raw casing; they carry their families without
        // being recased, and the mixed-case other row stays outside the binary families.
        CharacterReview mixedCase = Row(workflow, "50");
        Assert.Equal(HeHis.Order(), mixedCase.PronounsByOriginalId["50"].Keys.Order());
        CharacterReview mixedOther = Row(workflow, "60");
        Assert.Equal(HeThey.Order(), mixedOther.PronounsByOriginalId["60"].Keys.Order());
    }
}
