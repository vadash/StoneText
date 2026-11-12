using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;
using Xunit.Abstractions;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The real-BookNLP error profile of chapter 243 of The Hundred Reigns: where the big model
/// misattributes dialogue against the hand adjudication in tests/fixtures/real-book-243/.
/// Run doc: tests/fixtures/real-book-243/README.md.
/// Manual only: needs the fetched model cache, the real book fixture, and minutes on CPU.
/// Never a gate — the default tier excludes Tier=Slow, and this test skips unless
/// STONETEXT_RUN_REAL_BOOK_243=1 is set, so -Slow runs stay green without the book.
/// To run: set the variable and run with -Filter 'FullyQualifiedName~RealBook243ErrorProfile'.
/// </summary>
[Trait("Tier", "Slow")]
public sealed class RealBook243ErrorProfile
{
    private const string RunVariable = "STONETEXT_RUN_REAL_BOOK_243";

    private const string FixtureEpub = "real243.epub";

    private readonly ITestOutputHelper _output;

    public RealBook243ErrorProfile(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Big_model_error_profile_against_the_hand_adjudication()
    {
        if (Environment.GetEnvironmentVariable(RunVariable) != "1")
            return;

        string caseDirectory = WorkPaths.NewCaseDirectory("real-book-243");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = FixtureEpubPath(caseDirectory);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "24300000-0000-0000-0000-000000000000",
            (job, cancellation, progress) => RealAnalyze(job, cancellation, progress));
        workflow.Import(epub);
        workflow.Analyze();

        AnalysisResult analysis = workflow.ReadSnapshot().Analysis!;
        _output.WriteLine($"characters={analysis.Characters.Count}");
        foreach (CharacterReview row in analysis.Characters)
            _output.WriteLine($"row id={row.CharacterId} name={row.DisplayName} passages={row.PassageCount}");
        _output.WriteLine($"unknown_spans={analysis.UnknownSpans.Count}");
    }

    private static string FixtureEpubPath(string caseDirectory)
    {
        string source = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "real-book-243", FixtureEpub);
        if (!File.Exists(source))
            throw new InvalidOperationException(
                $"The real-book fixture is missing: {source} is not committed. "
                + "It is a hand-built fixture from a private book and ships with the repo.");
        string target = Path.Combine(caseDirectory, FixtureEpub);
        File.Copy(source, target);
        return target;
    }

    private static AnalysisResult RealAnalyze(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress)
    {
        string modelsRoot = Path.Combine(WorkPaths.CacheRoot, "worker", "models");
        if (!Directory.Exists(Path.Combine(modelsRoot, "booknlp", "big")))
        {
            throw new InvalidOperationException(
                $"The BookNLP model cache is missing under {modelsRoot}. Run build/Invoke-Fetch.ps1 first.");
        }
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        client.Run(new WorkerRunOptions
        {
            PythonExecutable = Path.Combine(WorkPaths.CacheRoot, "worker", "runtime", "booknlp", "python.exe"),
            WorkerScript = Path.Combine(scripts, "worker.py"),
            WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.GetDirectoryName(job.InputFile)!,
            ResultFile = job.ResultFile,
            ModelsRoot = modelsRoot,
            HandshakeTimeout = TimeSpan.FromSeconds(120),
            TotalTimeout = TimeSpan.FromMinutes(30),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }
}
