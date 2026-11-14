using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The deterministic attribution book: two included chapters plus an excluded cover. Chapter
/// texts are exactly what the importer extracts, heading included, so the canned BookNLP output
/// in tests/fixtures/analysis/booknlp_output lines up to the character offset.
/// </summary>
internal static class AnalysisFixtures
{
    public const string Chapter1Body = "Tom said, \"Hello there. How are you?\" Anna answered, \"I am fine.\"";
    public const string Chapter2Body = "Tom spoke again, \"Yes.\" \"Really?\" asked Anna. Sylas listened quietly and said nothing at all.";

    public const string Chapter1Text = "Ignored Heading" + Chapter1Body;
    public const string Chapter2Text = "Ignored Heading" + Chapter2Body;

    // The equal-count ranking book: Zoë (3 passages) outranks the tied 8/23/31 pair whose
    // lexicographic order ("23" < "31" < "8") differs from numeric identity order. Chapter 1
    // carries a non-ASCII name and an astral emoji inside a quoted span.
    public const string RankingChapter1Body = "Zoë said, \"Go 🌻 now!\" Later \"Faster!\" she cried.";
    public const string RankingChapter2Body =
        "Zoë waved. Zoë said, \"Third!\" Ana spoke, \"Yes.\" \"No.\" \"Maybe.\" \"Fine.\" \"Sure.\" \"Ok.\"";

    public const string RankingChapter1Text = "Ignored Heading" + RankingChapter1Body;
    public const string RankingChapter2Text = "Ignored Heading" + RankingChapter2Body;

    public static string InputJson() => JsonSerializer.Serialize(new
    {
        protocol_version = 1,
        conversion_id = "fixture",
        chapters = new object[]
        {
            new { spine_index = 1, source_href = "Text/ch01.xhtml", text = Chapter1Text },
            new { spine_index = 2, source_href = "Text/ch02.xhtml", text = Chapter2Text },
        },
    });

    public static string RankingInputJson() => JsonSerializer.Serialize(new
    {
        protocol_version = 1,
        conversion_id = "fixture",
        chapters = new object[]
        {
            new { spine_index = 1, source_href = "Text/ch01.xhtml", text = RankingChapter1Text },
            new { spine_index = 2, source_href = "Text/ch02.xhtml", text = RankingChapter2Text },
        },
    });

    // The shared merge book: Tom (male evidence), Anna (she/her), and Annamary (absent evidence)
    // at two dialogue passages each, so every evidence suggestion is exercised unmerged and the
    // frozen character order is 3, 12, 15. Offsets line up with booknlp_output_merge.
    public const string MergeChapter1Body =
        "Tom said, \"Where is Anna?\" Annamary answered, \"She left.\" Anna spoke, \"Here.\"";
    public const string MergeChapter2Body =
        "Tom left, \"Bye.\" \"Why?\" asked Anna. Annamary said, \"Goodbye now.\" \"Quiet,\" whispered Annamary.";

    public static string MergeEpub(string caseDirectory, string fileName) =>
        EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", MergeChapter1Body)
            .AddChapter("Text/ch02.xhtml", MergeChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, fileName);

    /// <summary>
    /// The production analysis seam with the bundled worker swapped for a canned BookNLP output:
    /// same client, same protocol, no big model.
    /// </summary>
    public static AnalysisResult FixtureAnalyze(
        string cannedDirectory, AnalysisJob job, CancellationToken cancellation,
        IProgress<WorkerProtocol.AnalysisProgress>? progress, Action<int>? processStarted = null)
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
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", cannedDirectory),
            ResultFile = job.ResultFile,
            ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
            ProcessStarted = processStarted,
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }
}
