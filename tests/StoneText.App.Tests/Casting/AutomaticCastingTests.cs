using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// Automatic casting at the public BookWorkflow seam over the real fixture workers: the
/// deterministic proximity-weighted pass that fills only the characters without a manual
/// voice assignment. Every weight-sensitive assertion is a resulting-cast outcome whose
/// comment carries the hand-computed weights; readiness names the exhausted-pool collisions.
/// The scenario book (booknlp_output_proximity_scenarios) engineers five independent
/// chapters — three-turn and two-turn gaps, three-turn-across-unknown lengthening, narration
/// between adjacent turns, and a cross-chapter pair — so a weight or turn-counting bug flips
/// a visible assignment. Automatic choices never synthesize, never start a conversion, and
/// never reserve against a later manual decision.
/// </summary>
[Collection("WorkerProcesses")]
public sealed partial class AutomaticCastingTests
{
    // The writer-fixture book (booknlp_output_proximity): Abel (he/his → male), Baker
    // (she/her → female), Charlie (absent evidence → unrestricted). Chapter 1 dialogue turns:
    // Abel Baker Charlie; chapter 2: Abel Unknown Baker.
    //   weight(Abel,Baker)   = 3 (ch1, one turn) + 2 (ch2, unknown between) = 5
    //   weight(Abel,Charlie) = 2 (ch1, two turns)                           = 2
    //   weight(Baker,Charlie)= 3 (ch1, one turn)                            = 3
    // Totals: Baker 8, Abel 7, Charlie 5; counts 2/2/1; order Baker, Abel, Charlie.
    private const string ProximityChapter1Body =
        "Abel said, \"Alpha one.\" Baker said, \"Bravo two.\" \"Charlie three,\" said Charlie.";
    private const string ProximityChapter2Body =
        "Abel spoke, \"Delta one.\" The wind muttered, \"Unknown words.\" Baker replied, \"Echo two.\"";

    // The scenario book (booknlp_output_proximity_scenarios): fifteen single-passage
    // characters across six independent chapters — three-turn and two-turn gaps,
    // three-turn-across-unknown lengthening, narration between adjacent turns, and a
    // cross-chapter pair — so a weight or turn-counting bug flips a visible assignment.
    // With only two eligible UK voices the whole pass is one deterministic vector: the
    // processing order (weight desc, count desc, identity asc), the collision-cost choice
    // (Abe, Bil, Jo, Lee, and Max take the side their assigned neighbors' edges make
    // cheaper), the identity tie-break (Ace lands on Ryan only because it sorts before
    // Sonia at zero cost and equal usage), the least-used tie-breaks (Kay, Eve, Hal, Ove,
    // and the weight-zero Gia and Nel take the lighter side of the pool), and the forced
    // collisions' readiness conflicts. The dedicated flip books below pin the
    // unknown-turn, narration, and boundary behaviors that a global run cannot isolate.
    private const string ScenarioChapter1Body = "Abe said, \"One.\" Ace said, \"Two.\" Bil said, \"Three.\"";
    private const string ScenarioChapter2Body = "Dan said, \"One.\" Eve said, \"Two.\" \"Hey.\" Fay said, \"Four.\"";
    private const string ScenarioChapter3Body =
        "Gia said, \"One.\" \"Two.\" \"Three.\" \"Four.\" Hal said, \"Five.\" Ivo said, \"Six.\"";
    private const string ScenarioChapter4Body =
        "Jo said, \"One.\" The wind hummed. Kay said, \"Two.\" The wind hummed. \"Three.\" said Lee.";
    private const string ScenarioChapter5Body = "Ove said, \"Zero.\" Max said, \"One.\"";
    private const string ScenarioChapter6Body = "\"Unknown.\" \"Unknown.\" Nel said, \"Three.\"";

    // The dedicated flip books isolate one turn-counting behavior each, so the hand-derived
    // vector is a two-voice independent pass whose every assignment is weight-exact:
    //   unknown_gap: Gia —unknown—unknown—unknown— Hal —1— Ivo. The three unknowns push Gia
    //     four turns from Hal, so only w(Hal,Ivo)=3 exists (totals Hal 3, Ivo 3, Gia 0):
    //     Hal takes Ryan, Ivo takes Sonia, and weight-zero Gia lands on Ryan by least-used.
    //     Skipping unknowns in the turn count adds w(Gia,Hal)=3 and w(Gia,Ivo)=2, Gia
    //     processes at weight 5, and her cost comparison sends her to Sonia.
    //   narration: Jo —narration— Kay —narration— Lee. Narration occupies no turn and does
    //     not reset proximity: w(Jo,Kay)=3, w(Kay,Lee)=3, w(Jo,Lee)=2 (totals Jo 5, Kay 6,
    //     Lee 5) → Kay Ryan, Jo Sonia (cost 3), Lee Sonia (cost 2 < 3). Counting narration
    //     as a turn or resetting at it breaks the Kay–Jo edge, Jo falls to weight zero, and
    //     Jo lands on Ryan instead.
    //   boundary: ch1 "Ove Max" (w(Ove,Max)=3, Max last turn), ch2 "Unknown Unknown Nel".
    //     No edge crosses the boundary: totals Max 3, Ove 3, Nel 0 → Max Ryan, Ove Sonia,
    //     Nel Ryan (least-used). A boundary edge adds w(Max,Nel)=3 and both Nel and Ove
    //     flip sides of the pool.

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Natasha = new("edge", "en-AU-NatashaNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference Sonia = new("edge", "en-GB-SoniaNeural");

    private static readonly AccentSelection UkOnly = new(false, true, false);
    private static readonly AccentSelection UsOnly = new(true, false, false);
    private static readonly AccentSelection OtherOnly = new(false, false, true);
    private static readonly AccentSelection UkAndOther = new(false, true, true);
    private static readonly AccentSelection AllAccents = new(true, true, true);

    private static EdgeProviderOptions FixtureOptions(string mode) =>
        EdgeCatalogTests.Options(mode) with
        {
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
        };

    private static string ProximityEpub(string caseDirectory, string fileName = "proximity.epub")
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ProximityChapter1Body)
            .AddChapter("Text/ch02.xhtml", ProximityChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string ScenarioEpub(string caseDirectory, string fileName = "scenarios.epub")
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ScenarioChapter1Body)
            .AddChapter("Text/ch02.xhtml", ScenarioChapter2Body)
            .AddChapter("Text/ch03.xhtml", ScenarioChapter3Body)
            .AddChapter("Text/ch04.xhtml", ScenarioChapter4Body)
            .AddChapter("Text/ch05.xhtml", ScenarioChapter5Body)
            .AddChapter("Text/ch06.xhtml", ScenarioChapter6Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml",
                "Text/ch04.xhtml", "Text/ch05.xhtml", "Text/ch06.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string SingleChapterEpub(string caseDirectory, string body, string fileName)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", body)
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string BoundaryEpub(string caseDirectory)
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ScenarioChapter5Body)
            .AddChapter("Text/ch02.xhtml", ScenarioChapter6Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "boundary.epub");
    }

    private static BookWorkflow AnalyzedWorkflow(
        string caseDirectory, string epubPath, string fixtureDirectory, TtsProviderRegistry? providers = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "44444444-4444-4444-4444-444444444444",
            (job, cancellation, progress) => FixtureAnalyze(job, progress, fixtureDirectory, cancellation),
            providers);
        workflow.Import(epubPath);
        workflow.Analyze();
        return workflow;
    }

    private static AnalysisResult FixtureAnalyze(
        AnalysisJob job, IProgress<WorkerProtocol.AnalysisProgress>? progress,
        string fixtureDirectory, CancellationToken cancellation)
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

    private static CastRole Role(BookWorkflow workflow, string characterId) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.CharacterId == characterId);

    private static string[] WorkflowCastVector(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.ReadSnapshot().Cast.StateOf(Role(workflow, id))?.Assignment is { } assignment
                ? (id, (VoiceReference?)assignment.Voice)
                : (id, null))
            .Select(entry => $"{entry.id}={entry.Item2?.VoiceId ?? "unassigned"}")
            .ToArray();

    private static VoiceReference[] AssignmentsOf(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.ReadSnapshot().Cast.StateOf(Role(workflow, id))!.Assignment!.Voice).ToArray();

    private static CastAssignment[] AssignmentsOfRecords(BookWorkflow workflow, string[] characterIds) =>
        characterIds.Select(id => workflow.ReadSnapshot().Cast.StateOf(Role(workflow, id))?.Assignment!).ToArray();
}

