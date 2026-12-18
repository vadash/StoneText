using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// The resident Edge worker pool driven through the real fixture process: sequential catalog and
/// synthesis requests reuse one process, concurrent requests use the configured process count,
/// release retires the warm process, and idle timeout plus maximum lifetime retire a process on
/// their own timers so the next request starts a fresh one.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EdgeResidentTests
{
    [Fact]
    public void Two_sequential_synthesis_calls_reuse_one_resident_worker()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-resident-sequential");
        string logPath = Path.Combine(caseDirectory, "fixture.log");
        using var provider = new EdgeProvider(Options("resident-mp3", caseDirectory, logPath));

        TtsSynthesisResult first = Chunk(provider, caseDirectory, "first");
        TtsSynthesisResult second = Chunk(provider, caseDirectory, "second");

        Assert.Equal(63 * 576 / 24000.0, first.DurationSeconds, 6);
        Assert.Equal(63 * 576 / 24000.0, second.DurationSeconds, 6);
        Assert.True(File.Exists(first.OutputPath));
        Assert.True(File.Exists(second.OutputPath));
        EdgeLogEntry[] requests = [.. Entries(logPath).Where(entry => entry.Event == "request" && entry.Op == "synthesize")];
        Assert.Equal(2, requests.Length);
        Assert.Single(requests.Select(entry => entry.Pid).Distinct());
        Assert.Equal(["first", "second"], requests.Select(entry => Path.GetFileNameWithoutExtension(entry.Dest!)).ToArray());
    }

    [Fact]
    public void Catalog_and_synthesis_share_one_resident_worker()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-resident-catalog");
        string logPath = Path.Combine(caseDirectory, "fixture.log");
        using var provider = new EdgeProvider(Options("resident-mixed", caseDirectory, logPath));

        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);
        TtsSynthesisResult synthesis = Chunk(provider, caseDirectory, "after-catalog");

        Assert.NotEmpty(catalog.Records);
        Assert.True(File.Exists(synthesis.OutputPath));
        EdgeLogEntry[] requests = [.. Entries(logPath).Where(entry => entry.Event == "request")];
        Assert.Equal(["catalog", "synthesize"], requests.Select(entry => entry.Op ?? "").ToArray());
        Assert.Single(requests.Select(entry => entry.Pid).Distinct());
    }

    [Fact]
    public async Task Concurrent_requests_use_the_configured_number_of_worker_processes()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-resident-concurrent");
        string logPath = Path.Combine(caseDirectory, "fixture.log");
        using var provider = new EdgeProvider(Options(
            "resident-mp3", caseDirectory, logPath, concurrency: 2, delayMs: 400));
        using var start = new ManualResetEventSlim(initialState: false);
        Task<TtsSynthesisResult> first = Task.Factory.StartNew(
            () => Chunk(provider, caseDirectory, "first", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Task<TtsSynthesisResult> second = Task.Factory.StartNew(
            () => Chunk(provider, caseDirectory, "second", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        start.Set();

        TtsSynthesisResult[] results = await Task.WhenAll(first, second);

        Assert.All(results, result => Assert.True(File.Exists(result.OutputPath)));
        int[] pids =
        [
            .. Entries(logPath)
                .Where(entry => entry.Event == "request" && entry.Op == "synthesize")
                .Select(entry => entry.Pid)
                .Distinct(),
        ];
        Assert.Equal(2, pids.Length);
    }

    [Fact]
    public void Release_workers_retires_the_idle_process_and_the_next_request_starts_fresh()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-resident-release");
        string logPath = Path.Combine(caseDirectory, "fixture.log");
        using var provider = new EdgeProvider(Options("resident-mp3", caseDirectory, logPath));

        Chunk(provider, caseDirectory, "first");
        int firstPid = RequestPid(logPath, 0);
        provider.ReleaseWorkers();
        Chunk(provider, caseDirectory, "second");
        int secondPid = RequestPid(logPath, 1);

        Assert.NotEqual(firstPid, secondPid);
    }

    [Fact]
    public void Idle_timeout_retires_the_idle_worker_on_its_timer()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-resident-idle");
        string logPath = Path.Combine(caseDirectory, "fixture.log");
        using var provider = new EdgeProvider(Options(
            "resident-mp3", caseDirectory, logPath, idleTimeout: TimeSpan.FromMilliseconds(150)));

        Chunk(provider, caseDirectory, "first");
        int firstPid = RequestPid(logPath, 0);
        Assert.True(
            SpinWait.SpinUntil(() => !ProcessAlive(firstPid), TimeSpan.FromSeconds(5)),
            "the idle worker process did not retire after its idle timeout");
        Chunk(provider, caseDirectory, "second");
        int secondPid = RequestPid(logPath, 1);

        Assert.NotEqual(firstPid, secondPid);
    }

    [Fact]
    public void A_worker_at_its_maximum_lifetime_is_replaced_for_the_next_request()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("edge-resident-lifetime");
        string logPath = Path.Combine(caseDirectory, "fixture.log");
        using var provider = new EdgeProvider(Options(
            "resident-mp3", caseDirectory, logPath, workerLifetime: TimeSpan.Zero));

        Chunk(provider, caseDirectory, "first");
        Chunk(provider, caseDirectory, "second");

        Assert.NotEqual(RequestPid(logPath, 0), RequestPid(logPath, 1));
    }

    private static EdgeProviderOptions Options(
        string mode,
        string caseDirectory,
        string logPath,
        int concurrency = 2,
        int? delayMs = null,
        TimeSpan? idleTimeout = null,
        TimeSpan? workerLifetime = null)
    {
        EdgeProviderOptions options = EdgeCatalogTests.Options(mode);
        var environment = new Dictionary<string, string>(options.ChildEnvironment, StringComparer.Ordinal)
        {
            ["EDGE_FIXTURE_LOG"] = logPath,
        };
        if (delayMs is { } delay)
            environment["EDGE_FIXTURE_DELAY_MS"] = delay.ToString(CultureInfo.InvariantCulture);
        return options with
        {
            WorkingDirectory = caseDirectory,
            ChildEnvironment = environment,
            ConfiguredConcurrency = concurrency,
            IdleTimeout = idleTimeout ?? TimeSpan.FromMinutes(2),
            WorkerLifetime = workerLifetime ?? TimeSpan.FromMinutes(30),
        };
    }

    private static TtsSynthesisResult Chunk(EdgeProvider provider, string caseDirectory, string name) =>
        provider.Synthesize(
            new TtsSynthesisRequest(
                new VoiceReference(EdgeProvider.ProviderId, "en-US-AriaNeural"),
                "Hello.",
                Path.Combine(caseDirectory, name + ".mp3")),
            TtsSynthesisSettings.Default,
            CancellationToken.None);

    private static TtsSynthesisResult Chunk(
        EdgeProvider provider, string caseDirectory, string name, ManualResetEventSlim start)
    {
        start.Wait();
        return Chunk(provider, caseDirectory, name);
    }

    private static EdgeLogEntry[] Entries(string logPath)
    {
        if (!File.Exists(logPath))
            return [];
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return
        [
            .. File.ReadAllLines(logPath)
                .Where(line => line.Length > 0)
                .Select(line => JsonSerializer.Deserialize<EdgeLogEntry>(line, options)!),
        ];
    }

    private static int RequestPid(string logPath, int index) =>
        Entries(logPath)
            .Where(entry => entry.Event == "request" && entry.Op == "synthesize")
            .ElementAt(index)
            .Pid;

    private static bool ProcessAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private sealed record EdgeLogEntry(string Event, int Pid, string? Op, string? Id, string? Dest);
}
