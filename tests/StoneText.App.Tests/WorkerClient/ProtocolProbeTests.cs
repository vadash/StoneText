using System.Diagnostics;
using System.Text.Json;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.WorkerClient;

/// <summary>
/// The shared worker protocol accepts only an integer protocol version. Python equality would
/// let JSON <c>true</c> and <c>1.0</c> through as 1, so the real protocol module is exercised
/// through the pinned interpreter for every value shape a client can send.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class ProtocolProbeTests
{
    [Fact]
    public void Parse_request_accepts_integer_one_and_rejects_bool_float_and_string()
    {
        using JsonDocument document = JsonDocument.Parse(RunProbeProcess());
        Dictionary<string, JsonElement> cases = document.RootElement.EnumerateArray()
            .ToDictionary(item => item.GetProperty("case").GetString()!);

        JsonElement accepted = cases["integer"];
        Assert.True(accepted.GetProperty("accepted").GetBoolean());
        Assert.Equal("id-integer", accepted.GetProperty("id").GetString());

        foreach (string rejected in new[] { "bool", "float", "string" })
        {
            JsonElement result = cases[rejected];
            Assert.False(result.GetProperty("accepted").GetBoolean());
            Assert.Contains(
                "protocol version mismatch",
                result.GetProperty("message").GetString(),
                StringComparison.Ordinal);
        }
    }

    private static string RunProbeProcess()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("protocol-probe");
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
        start.ArgumentList.Add(Path.Combine(scripts, "protocol_probe.py"));

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The protocol probe did not finish within 60 s.");
        }
        string output = stdout.GetAwaiter().GetResult();
        string error = stderr.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, $"The protocol probe failed: {error}");
        return output;
    }
}
