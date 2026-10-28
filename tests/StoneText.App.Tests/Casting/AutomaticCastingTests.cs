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
/// deterministic pass that fills only the characters without a manual voice. A voice any role
/// already holds is never offered again, so a pass either takes an unused voice or blocks the
/// role with a reason and its three remedies. Automatic choices never synthesize, never start a
/// conversion, and never reserve against a later manual decision.
/// </summary>
[Collection("WorkerProcesses")]
public sealed partial class AutomaticCastingTests
{
    // The writer-fixture book (booknlp_output_proximity): Abel (he/his → male), Baker
    // (she/her → female), Charlie (absent evidence → unrestricted). Chapter 1 dialogue turns:
    // Abel Baker Charlie; chapter 2: Abel Unknown Baker. Two dialogue passages each for Abel
    // and Baker, one for Charlie, so the pass processes Baker, Abel, then Charlie.
    private const string DialogueChapter1Body =
        "Abel said, \"Alpha one.\" Baker said, \"Bravo two.\" \"Charlie three,\" said Charlie.";
    private const string DialogueChapter2Body =
        "Abel spoke, \"Delta one.\" The wind muttered, \"Unknown words.\" Baker replied, \"Echo two.\"";

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Natasha = new("edge", "en-AU-NatashaNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference FemaleFallback = new("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback = new("phonon", ScriptedProviderDescriptions.MaleFallbackVoice);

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

    private static string DialogueEpub(string caseDirectory, string fileName = "dialogue.epub")
    {
        return EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", DialogueChapter1Body)
            .AddChapter("Text/ch02.xhtml", DialogueChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, fileName);
    }

    /// <summary>
    /// The workflow every test in this class starts from: the real fixture worker plus the two
    /// providers a complete cast needs, with the catalog read once.
    /// </summary>
    private static BookWorkflow CastingWorkflow(string caseDirectory)
    {
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok"))));
        workflow.RefreshCatalog(CancellationToken.None);
        return workflow;
    }

    /// <summary>
    /// Assigns the four fixed rows so automatic casting and readiness speak about the characters
    /// alone. The narrator and the unknown speaker take Edge voices that leave the male and female
    /// pools for the characters untouched; the fallback rows take their own gendered Phonon voices.
    /// </summary>
    private static void AssignFixedRows(BookWorkflow workflow)
    {
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), NoGender);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), Katja);
    }

    private static CastRole FixedRole(BookWorkflow workflow, CastRoleKind kind) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == kind);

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
