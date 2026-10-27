using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using StoneText.App.Analysis;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.WorkerClient;
using Xunit;

namespace StoneText.App.Tests.WorkerClient;

/// <summary>
/// The interpreter arguments every worker launch carries. -I isolates the child from ambient
/// machine state; -B is the only thing that stops the child writing bytecode beside the bundled
/// worker and its vendored packages, because -I implies -E and the child therefore ignores
/// PYTHONDONTWRITEBYTECODE. A first run without -B left 265 __pycache__ directories and 1665
/// .pyc files in a published release; the slow test below proves both halves on the pinned
/// embeddable runtime.
/// </summary>
public sealed class WorkerLaunchArgumentsTests
{
    private static WorkerRunOptions Options(string workerScript) => new()
    {
        PythonExecutable = "python.exe",
        WorkerScript = workerScript,
        WorkingDirectory = WorkPaths.RepoRoot,
        InputFile = "input.json",
        OutputDirectory = "output",
        ResultFile = "result.json",
        ModelsRoot = "models",
    };

    [Fact]
    public void Worker_launch_arguments_separate_bytecode_writes_and_isolate_the_child()
    {
        string arguments = WorkerClientLaunch.Arguments(Options(@"C:\bundle\workers\booknlp\worker.py"));

        Assert.Equal(@"-B -I -X utf8 ""C:\bundle\workers\booknlp\worker.py""", arguments);
        Assert.StartsWith("-B ", arguments, StringComparison.Ordinal);
        Assert.Contains(" -I ", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Worker_extra_arguments_stay_behind_the_script()
    {
        WorkerRunOptions options = Options("worker.py") with { WorkerArguments = "--self-check" };

        Assert.Equal("-B -I -X utf8 \"worker.py\" --self-check", WorkerClientLaunch.Arguments(options));
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public void Isolated_runtime_writes_bytecode_only_when_the_launch_omits_dash_B()
    {
        (string python, string _) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("bytecode-flag");
        string packages = Path.Combine(caseDirectory, "packages");
        Directory.CreateDirectory(packages);
        File.WriteAllText(Path.Combine(packages, "flagprobe.py"), "VALUE = 41 + 1\n");
        string probeFile = Path.Combine(caseDirectory, "probe.py");
        File.WriteAllText(
            probeFile,
            $"import sys\nsys.path.insert(0, {System.Text.Json.JsonSerializer.Serialize(packages)})\nimport flagprobe\nprint(flagprobe.VALUE)\n");

        (string stdout, int exitCode) = RunCaptured(python, $"-I \"{probeFile}\"", caseDirectory);
        Assert.Equal(0, exitCode);
        Assert.Equal("42", stdout.Trim());
        string[] cacheDirectories = Directory.GetDirectories(packages, "__pycache__", SearchOption.AllDirectories);
        Assert.NotEmpty(cacheDirectories);

        foreach (string cache in cacheDirectories)
            Directory.Delete(cache, recursive: true);

        (stdout, exitCode) = RunCaptured(python, $"-B -I \"{probeFile}\"", caseDirectory);
        Assert.Equal(0, exitCode);
        Assert.Equal("42", stdout.Trim());
        Assert.Empty(Directory.GetDirectories(packages, "__pycache__", SearchOption.AllDirectories));
    }

    private static (string StdOut, int ExitCode) RunCaptured(string executable, string arguments, string workingDirectory)
    {
        using var job = JobObject.CreateKillOnClose();
        WinProcess.StartedChild child = WinProcess.StartSuspended(
            executable,
            arguments,
            workingDirectory,
            WinProcess.MergedEnvironment(new Dictionary<string, string>()),
            ChildLaunchAttributes.Normal,
            out WinProcess.ISuspendedChildResumer resume);
        using (child)
        {
            job.Assign(child.ProcessHandle);
            resume.Resume();
            using var stdout = new StreamReader(
                new FileStream(new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false),
                System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            string stdoutText = stdout.ReadToEnd();
            Assert.True(child.WaitForExit(60_000), "the probe process must finish within 60s");
            return (stdoutText, child.ExitCode);
        }
    }
}
