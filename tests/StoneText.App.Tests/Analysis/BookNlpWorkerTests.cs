using System.Diagnostics;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// BookNLP worker normalization and cancellation at the real-process seam: a quote that crosses a
/// chapter boundary clamps to its starting chapter and the run completes, and a cancellation that
/// lands during model load surfaces as the protocol cancelled event rather than a generic error.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class BookNlpWorkerTests
{
    private const string Chapter1 = "Tom said, \"Hello";
    private const string Chapter2 = "world.\" Anna said, \"Yes.\"";

    [Fact]
    public void Cross_chapter_quote_clamps_to_its_starting_chapter_and_the_run_completes()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("booknlp-cross-chapter");
        string temp = Path.Combine(caseDirectory, "tmp");
        string canned = Path.Combine(caseDirectory, "canned");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(canned);
        WriteCannedOutput(canned);
        var options = new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "attribution_worker.py"),
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
            InputFile = Path.Combine(caseDirectory, "input.json"),
            OutputDirectory = canned,
            ResultFile = Path.Combine(caseDirectory, "result.json"),
            ModelsRoot = caseDirectory,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
            ExitTimeout = TimeSpan.FromSeconds(30),
            CancelGracePeriod = TimeSpan.FromSeconds(20),
        };
        File.WriteAllText(options.InputFile, JsonSerializer.Serialize(new
        {
            protocol_version = 1,
            conversion_id = "cross-chapter",
            chapters = new object[]
            {
                new { spine_index = 1, text = Chapter1 },
                new { spine_index = 2, text = Chapter2 },
            },
        }));
        using var job = JobObject.CreateKillOnClose();

        WorkerRunOutcome outcome = new BookNlpWorkerClient(job).Run(options, CancellationToken.None);

        Assert.Equal("done", outcome.DoneEvent.Event);
        AnalysisResult result = AnalysisResult.FromJson(File.ReadAllText(options.ResultFile), options.ResultFile);
        Assert.Equal(["0", "1"], result.Characters.Select(character => character.CharacterId).ToArray());
        CharacterReview tom = result.Characters.Single(character => character.CharacterId == "0");
        Assert.Equal([new SourceSpan(1, 10, 16)], tom.Spans.ToArray());
        Assert.Equal(["\"Hello"], tom.Samples.ToArray());
        CharacterReview anna = result.Characters.Single(character => character.CharacterId == "1");
        Assert.Equal([new SourceSpan(2, 19, 25)], anna.Spans.ToArray());
        Assert.Equal(["\"Yes.\""], anna.Samples.ToArray());
    }

    [Fact]
    public void Cancel_probe_reports_analysis_cancelled_and_worker_cancelled_event()
    {
        using JsonDocument document = JsonDocument.Parse(RunProbeProcess());
        JsonElement root = document.RootElement;

        JsonElement pre = root.GetProperty("analysisPreCancelled");
        Assert.Equal("AnalysisCancelled", pre.GetProperty("exception").GetString());
        Assert.Equal(0, pre.GetProperty("constructorCalls").GetInt32());
        JsonElement mid = root.GetProperty("analysisMidLoad");
        Assert.Equal("AnalysisCancelled", mid.GetProperty("exception").GetString());
        Assert.Equal(1, mid.GetProperty("constructorCalls").GetInt32());

        AssertWorkerCancelled(root.GetProperty("workerPreCancelled"), "probe-pre", expectedConstructorCalls: 0);
        AssertWorkerCancelled(root.GetProperty("workerMidLoad"), "probe-mid", expectedConstructorCalls: 1);
    }

    private static void AssertWorkerCancelled(JsonElement observation, string correlationId, int expectedConstructorCalls)
    {
        Assert.Equal(JsonValueKind.Null, observation.GetProperty("raised").ValueKind);
        Assert.Equal(expectedConstructorCalls, observation.GetProperty("constructorCalls").GetInt32());
        Assert.False(observation.GetProperty("resultExists").GetBoolean());
        JsonElement[] events = observation.GetProperty("events").EnumerateArray().ToArray();
        Assert.NotEmpty(events);
        JsonElement last = events[^1];
        Assert.Equal("cancelled", last.GetProperty("event").GetString());
        Assert.Equal(correlationId, last.GetProperty("id").GetString());
        Assert.DoesNotContain(events, item => item.GetProperty("event").GetString() is "done" or "error");
    }

    private static void WriteCannedOutput(string directory)
    {
        File.WriteAllText(Path.Combine(directory, "book.tokens"),
            "paragraph_ID\tsentence_ID\ttoken_ID_within_sentence\ttoken_ID_within_document\tword\tlemma\tbyte_onset\tbyte_offset\tPOS_tag\tfine_POS_tag\tdependency_relation\tsyntactic_head_ID\tevent\n"
            + "0\t1\t0\t0\tTom\ttom\t0\t3\tNN\tNN\troot\t0\tO\n"
            + "0\t1\t1\t1\t\"Hello\t\"hello\t10\t16\tNN\tNN\troot\t0\tO\n"
            + "1\t1\t0\t2\tworld.\"\tworld.\"\t18\t25\tNN\tNN\troot\t0\tO\n"
            + "1\t1\t1\t3\tAnna\tanna\t26\t30\tNN\tNN\troot\t0\tO\n"
            + "1\t1\t2\t4\t\"Yes.\"\t\"yes.\"\t37\t43\tNN\tNN\troot\t0\tO\n");
        File.WriteAllText(Path.Combine(directory, "book.quotes"),
            "quote_start\tquote_end\tmention_start\tmention_end\tmention_phrase\tchar_id\tquote\n"
            + "1\t2\t1\t2\tPROP\t0\t\"Hello world.\"\n"
            + "4\t4\t4\t4\tPROP\t1\t\"Yes.\"\n");
        File.WriteAllText(Path.Combine(directory, "book.book"),
            "{\"characters\": ["
            + "{\"id\": 0, \"mentions\": {\"proper\": [{\"c\": 1, \"n\": \"Tom\"}], \"common\": [], \"pronoun\": []}}, "
            + "{\"id\": 1, \"mentions\": {\"proper\": [{\"c\": 1, \"n\": \"Anna\"}], \"common\": [], \"pronoun\": []}}"
            + "]}");
    }

    private static string RunProbeProcess()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("booknlp-cancel-probe");
        Directory.CreateDirectory(caseDirectory);
        var start = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = caseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-X");
        start.ArgumentList.Add("utf8");
        start.ArgumentList.Add(Path.Combine(scripts, "booknlp_cancel_probe.py"));

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The BookNLP cancel probe did not finish within 60 s.");
        }
        string output = stdout.GetAwaiter().GetResult();
        string error = stderr.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, $"The BookNLP cancel probe failed: {error}");
        return output;
    }
}
