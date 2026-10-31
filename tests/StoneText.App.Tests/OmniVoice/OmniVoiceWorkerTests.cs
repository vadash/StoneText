using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The production workers/omnivoice/worker.py running in the staged CUDA embeddable runtime.
/// With CUDA_VISIBLE_DEVICES=-1 torch sees no device, so the CUDA-only provider must fail by
/// name instead of falling back to CPU. The vendored runtime is the production bundle output;
/// if it is absent the prerequisite is named and nothing is fetched.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class OmniVoiceWorkerTests
{
    private const string CudaUnavailableReason = "no usable CUDA device";

    [Fact]
    public void Staged_runtime_fails_by_name_when_no_cuda_device_is_visible()
    {
        string bundle = Path.Combine(WorkPaths.ScratchRoot, "worker-bundle");
        string python = Path.Combine(bundle, "runtime", "omnivoice", "python.exe");
        string worker = Path.Combine(bundle, "workers", "omnivoice", "worker.py");
        if (!File.Exists(python) || !File.Exists(worker))
        {
            throw new InvalidOperationException(
                $"The vendored OmniVoice runtime is not staged: {python} or {worker} is missing. "
                + "Run pwsh build/Invoke-Build.ps1 -WorkerManifest once to acquire the pinned CUDA assets into .work/scratch.");
        }

        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-self-check");
        (string output, int exitCode) = RunSelfCheck(python, worker, caseDirectory);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(CudaUnavailableReason, output, StringComparison.Ordinal);
        // The reason carries the vendored torch build, so a report from another torch is visible.
        Assert.Contains("2.8.0+cu128", output, StringComparison.Ordinal);
        // A CUDA-only provider must never present a CPU device or a CPU fallback as its outcome.
        Assert.DoesNotContain("cpu", output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Resident_worker_answers_two_invalid_requests_and_stays_alive()
    {
        string bundle = Path.Combine(WorkPaths.ScratchRoot, "worker-bundle");
        string python = Path.Combine(bundle, "runtime", "omnivoice", "python.exe");
        string worker = Path.Combine(bundle, "workers", "omnivoice", "worker.py");
        if (!File.Exists(python) || !File.Exists(worker))
        {
            throw new InvalidOperationException(
                $"The vendored OmniVoice runtime is not staged: {python} or {worker} is missing. "
                + "Run pwsh build/Invoke-Build.ps1 -WorkerManifest once to acquire the pinned CUDA assets into .work/scratch.");
        }

        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-resident");
        (string first, bool aliveAfterFirst, string second, bool aliveAfterSecond) =
            RunTwoInvalidRequests(python, worker, caseDirectory);

        using var firstEvent = JsonDocument.Parse(first);
        Assert.Equal("error", firstEvent.RootElement.GetProperty("event").GetString());
        Assert.Equal("invalid_request", firstEvent.RootElement.GetProperty("category").GetString());
        Assert.Equal("invalid-1", firstEvent.RootElement.GetProperty("id").GetString());
        Assert.Contains("text", firstEvent.RootElement.GetProperty("message").GetString()!, StringComparison.Ordinal);
        Assert.True(aliveAfterFirst, "the resident worker must stay alive after an invalid request");

        using var secondEvent = JsonDocument.Parse(second);
        Assert.Equal("error", secondEvent.RootElement.GetProperty("event").GetString());
        Assert.Equal("invalid_request", secondEvent.RootElement.GetProperty("category").GetString());
        Assert.Equal("invalid-2", secondEvent.RootElement.GetProperty("id").GetString());
        Assert.True(aliveAfterSecond, "the resident worker must survive both invalid requests");
    }

    private static (string First, bool AliveAfterFirst, string Second, bool AliveAfterSecond) RunTwoInvalidRequests(
        string python, string worker, string workingDirectory)
    {
        using var job = JobObject.CreateKillOnClose();
        WinProcess.StartedChild child = WinProcess.StartSuspended(
            python,
            $"-B \"{worker}\"",
            workingDirectory,
            WinProcess.MergedEnvironment(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["CUDA_VISIBLE_DEVICES"] = "-1",
            }),
            ChildLaunchAttributes.Normal,
            out WinProcess.ISuspendedChildResumer resume);
        using (child)
        {
            try
            {
                job.Assign(child.ProcessHandle);
                resume.Resume();
            }
            finally
            {
                resume.Dispose();
            }
            using var stdout = new StreamReader(
                new FileStream(new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false),
                Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            Assert.Contains("\"event\": \"started\"", ReadLine(stdout, "the started handshake"), StringComparison.Ordinal);

            child.WriteStdinLine(Request("invalid-1", workingDirectory));
            string first = ReadLine(stdout, "the first invalid-request answer");
            bool aliveAfterFirst = !child.WaitForExit(0);

            child.WriteStdinLine(Request("invalid-2", workingDirectory));
            string second = ReadLine(stdout, "the second invalid-request answer");
            bool aliveAfterSecond = !child.WaitForExit(0);
            return (first, aliveAfterFirst, second, aliveAfterSecond);
        }
    }

    private static string Request(string id, string workingDirectory) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = 1,
            ["id"] = id,
            ["op"] = "synthesize",
            ["voice"] = "en-female",
            ["text"] = "",
            ["instruct"] = "calm narration",
            ["dest"] = Path.Combine(workingDirectory, $"{id}.wav"),
        });

    private static string ReadLine(StreamReader reader, string what)
    {
        Task<string?> pending = reader.ReadLineAsync();
        if (!pending.Wait(60_000))
            throw new InvalidOperationException($"the worker did not answer {what} within 60s");
        return pending.GetAwaiter().GetResult()
            ?? throw new InvalidOperationException($"the worker closed stdout before {what}");
    }

    private static (string Output, int ExitCode) RunSelfCheck(string python, string worker, string workingDirectory)
    {
        using var job = JobObject.CreateKillOnClose();
        WinProcess.StartedChild child = WinProcess.StartSuspended(
            python,
            $"-B \"{worker}\" --self-check",
            workingDirectory,
            WinProcess.MergedEnvironment(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["CUDA_VISIBLE_DEVICES"] = "-1",
            }),
            ChildLaunchAttributes.Normal,
            out WinProcess.ISuspendedChildResumer resume);
        using (child)
        {
            job.Assign(child.ProcessHandle);
            resume.Resume();
            using var stdout = new StreamReader(
                new FileStream(new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false),
                Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            using var stderr = new StreamReader(
                new FileStream(new SafeFileHandle(child.StderrReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false),
                Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            // Torch initializes CUDA on import, so the diagnostic read must run beside stdout.
            Task<string> stderrText = stderr.ReadToEndAsync();
            string stdoutText = stdout.ReadToEnd();
            Assert.True(child.WaitForExit(120_000), "the self-check must finish within 120s");
            return (stdoutText + stderrText.GetAwaiter().GetResult(), child.ExitCode);
        }
    }
}
