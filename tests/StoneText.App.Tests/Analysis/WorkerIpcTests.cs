using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The real-process proofs that stay on live fixture workers: stdout EOF with no event is a
/// visible failure, the pinned real worker sends its spawn handshake on the original stdout
/// descriptor and shuts down cleanly, and the canned attribution fixture normalizes over real
/// IPC. The protocol failure matrix itself is proven once, in-process, against the scripted
/// transport in WorkerClientScriptedTests.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class WorkerIpcTests
{
    private static WorkerRunOptions Options(
        string mode, string scriptName = "fault_worker.py", string? outputDirectory = null)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory($"ipc-{mode}");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        return new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, scriptName),
            WorkerArguments = scriptName == "fault_worker.py" ? $"--mode {mode}" : "",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
            InputFile = Path.Combine(caseDirectory, "input.json"),
            OutputDirectory = outputDirectory ?? caseDirectory,
            ResultFile = Path.Combine(caseDirectory, "result.json"),
            ModelsRoot = caseDirectory,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
            ExitTimeout = TimeSpan.FromSeconds(30),
            CancelGracePeriod = TimeSpan.FromSeconds(20),
        };
    }

    private static AnalysisFailedException Failure(Action run)
    {
        var caught = Assert.Throws<AnalysisFailedException>(run);
        Assert.True(caught.Message.Length > 0, "a visible failure must carry a message");
        return caught;
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public void Premature_eof_without_any_event_is_a_visible_failure()
    {
        WorkerRunOptions options = Options("eof");
        using var job = JobObject.CreateKillOnClose();
        AnalysisFailedException failure = Failure(() => new BookNlpWorkerClient(job).Run(options, CancellationToken.None));

        Assert.Equal(AnalysisFailureKind.PrematureEof, failure.Kind);
    }

    [Fact]
    public void Attribution_fixture_worker_normalizes_canned_output_over_real_ipc()
    {
        WorkerRunOptions options = Options(
            "attribution", scriptName: "attribution_worker.py",
            outputDirectory: Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", "booknlp_output"));
        File.WriteAllText(options.InputFile, AnalysisFixtures.InputJson());
        using var job = JobObject.CreateKillOnClose();
        WorkerRunOutcome outcome = new BookNlpWorkerClient(job).Run(options, CancellationToken.None);

        Assert.Equal("done", outcome.DoneEvent.Event);
        AnalysisResult result = AnalysisResult.FromJson(File.ReadAllText(options.ResultFile), options.ResultFile);
        Assert.Equal(
            [("0", "Tom", 2), ("1", "Anna", 2)],
            result.Characters.Select(character => (character.CharacterId, character.DisplayName, character.PassageCount)).ToArray());
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public async Task Real_worker_sends_spawn_started_on_stdout_and_shuts_down_cleanly()
    {
        // The production worker redirects fd 1 to stderr before the analysis stack imports. The
        // protocol stream must pin the original stdout descriptor BEFORE that redirect, and the
        // spawn handshake must arrive on stdout before any request — otherwise the application
        // sees stdout EOF while the worker is still alive (observed live in the issue-17 smoke).
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("ipc-real-worker");
        Directory.CreateDirectory(caseDirectory);
        using var job = JobObject.CreateKillOnClose();
        WinProcess.StartedChild child = WinProcess.StartSuspended(
            python,
            $"-I -X utf8 \"{Path.Combine(scripts, "worker.py")}\"",
            caseDirectory,
            WinProcess.MergedEnvironment(new Dictionary<string, string>()),
            out WinProcess.ISuspendedChildResumer resume);
        using (child)
        {
            job.Assign(child.ProcessHandle);
            resume.Resume();

            using var stdout = new StreamReader(
                new FileStream(
                    new Microsoft.Win32.SafeHandles.SafeFileHandle(child.StdoutReadHandle, ownsHandle: false),
                    FileAccess.Read, 4096, isAsync: false),
                System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            string? line;
            try
            {
                line = await stdout.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
            }
            catch (TimeoutException)
            {
                child.Kill();
                Assert.Fail("the real worker sent no started handshake within 60s");
                return;
            }
            WorkerProtocol.WorkerEvent? started = line is null ? null : WorkerProtocol.Parse(line);
            Assert.NotNull(started);
            Assert.Equal(WorkerProtocol.Version, started!.Protocol);
            Assert.Equal("started", started.Event);

            child.WriteStdinLine(WorkerProtocol.ShutdownRequest("shutdown-check"));
            Assert.True(child.WaitForExit(30_000), "the real worker must exit after a shutdown request");
            Assert.Equal(0, child.ExitCode);
        }
    }
}
