using StoneText.App.Audio;
using System.Security.AccessControl;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Bootstrap and lock contracts exercised by the real published application shape: the built
/// StoneText.exe process, real config.json, real DATA folders. Every process runs on a throwaway
/// Windows desktop so no window can appear on or steal focus from the user's desktop. Tests in
/// this class share the executable-adjacent config.json and run sequentially.
/// </summary>
[CollectionDefinition("BootstrapProcesses", DisableParallelization = true)]
public sealed class BootstrapProcessCollection
{
}

[Collection("BootstrapProcesses")]
[Trait("Tier", "Slow")]
public sealed class BootstrapProcessTests : IDisposable
{

    static BootstrapProcessTests()
    {
        // The real apphost resolves FFmpeg beside itself, not from the test lane's environment.
        FfmpegTools tools = FfmpegFixture.Tools;
        string target = Path.Combine(AppContext.BaseDirectory, FfmpegTools.RelativeDirectory);
        Directory.CreateDirectory(target);
        File.Copy(tools.FfmpegPath, Path.Combine(target, FfmpegTools.FfmpegName), overwrite: true);
        File.Copy(tools.FfprobePath, Path.Combine(target, FfmpegTools.FfprobeName), overwrite: true);
    }

    private readonly string _caseDirectory = WorkPaths.NewCaseDirectory("bootstrap");

    public BootstrapProcessTests()
    {
        Assert.True(File.Exists(BootstrapHelpers.AppExePath), $"StoneText.exe was not found next to the tests: {BootstrapHelpers.AppExePath}");
    }

    public void Dispose()
    {
        try
        {
            File.Delete(BootstrapHelpers.ConfigPath);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Missing_config_names_the_file_and_exits_no_work()
    {
        DeleteConfig();
        string dataRoot = CreateDataRoot("missing-config");

        await AssertBootstrapFailsAsync(
            dataRoot,
            message => Assert.Contains(AppContext.BaseDirectory, message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Malformed_json_names_the_config_file()
    {
        BootstrapHelpers.WriteConfig("{ this is not json");
        string dataRoot = CreateDataRoot("malformed");

        await AssertBootstrapFailsAsync(
            dataRoot,
            message => Assert.Contains("config.json", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Wrong_schema_version_is_rejected_by_field()
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("schema")).Replace("\"schema_version\": 8", "\"schema_version\": 1", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("schema_version", message, StringComparison.Ordinal),
            message => Assert.Contains(AppContext.BaseDirectory, message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Missing_phonon_device_is_rejected_by_field()
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("phonon-device-missing"))
            .Replace("\"device\": \"cpu\", ", "", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("phonon.device", message, StringComparison.Ordinal),
            message => Assert.Contains(AppContext.BaseDirectory, message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unknown_phonon_device_is_rejected_by_field()
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("phonon-device-unknown"))
            .Replace("\"device\": \"cpu\"", "\"device\": \"vulkan\"", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("phonon.device", message, StringComparison.Ordinal),
            message => Assert.Contains("vulkan", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unset_data_root_is_rejected_by_field()
    {
        // An empty value is the portable data folder, so "unset" means the property is absent.
        BootstrapHelpers.WriteConfig(
            BootstrapHelpers.ValidConfig("").Replace("\"data_root\": \"\",", "", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("data_root", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Relative_data_root_is_rejected_by_field()
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig("relative\\data"));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("data_root", message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("2.5")]
    [InlineData("\"2\"")]
    public async Task Invalid_edge_concurrency_is_rejected_by_field(string value)
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("edge-concurrency"))
            .Replace("\"concurrency\": 2", $"\"concurrency\": {value}", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("edge.concurrency", message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("2.5")]
    [InlineData("\"3\"")]
    public async Task Invalid_phonon_cpu_threads_is_rejected_by_field(string value)
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("phonon-cpu-threads"))
            .Replace("\"cpu_threads\": 3", $"\"cpu_threads\": {value}", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("phonon.cpu_threads", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_export_concurrency_is_rejected_by_field()
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("export-concurrency"))
            .Replace("\"concurrency\": 4", "\"concurrency\": 0", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("export.concurrency", message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("499")]
    [InlineData("256001")]
    [InlineData("48000.5")]
    public async Task Out_of_range_bitrate_is_rejected_by_field(string value)
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("bitrate"))
            .Replace("\"bitrate_bps\": 48000", $"\"bitrate_bps\": {value}", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("export.bitrate_bps", message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("11")]
    [InlineData("-1")]
    [InlineData("7.5")]
    public async Task Out_of_range_compression_is_rejected_by_field(string value)
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(CreateDataRoot("compression"))
            .Replace("\"compression_level\": 7", $"\"compression_level\": {value}", StringComparison.Ordinal));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("export.compression_level", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Absent_data_root_names_the_path()
    {
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(Path.Combine(_caseDirectory, "data", "not-created")));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("not-created", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Data_root_that_is_a_file_is_rejected()
    {
        string filePath = Path.Combine(_caseDirectory, "plain-file");
        File.WriteAllText(filePath, "not a folder");
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(filePath));

        await AssertBootstrapFailsAsync(
            null,
            message => Assert.Contains("plain-file", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Held_data_root_is_refused_and_no_work_tree_is_created()
    {
        string dataRoot = CreateDataRoot("held-data");
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(dataRoot));
        using var blocker = new FileStream(
            Path.Combine(dataRoot, ".stonetext.lock"),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);

        using var desktop = DesktopSession.Create();
        using var app = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory);
        string message = await app.ReadStdErrLineAsync(TimeSpan.FromSeconds(20));
        Assert.Contains("already locked", message, StringComparison.Ordinal);

        Assert.False(Directory.Exists(Path.Combine(dataRoot, "work")));
    }

    [Fact]
    public async Task Unwritable_data_root_is_refused()
    {
        string dataRoot = CreateDataRoot("unwritable");
        DenyWrites(dataRoot);
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(dataRoot));
        try
        {
            using var desktop = DesktopSession.Create();
            using var app = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory);
            string message = await app.ReadStdErrLineAsync(TimeSpan.FromSeconds(20));
            Assert.Contains("unwritable", message, StringComparison.Ordinal);
        }
        finally
        {
            AllowWrites(dataRoot);
        }
    }

    [Fact]
    public async Task Refused_config_writes_its_reason_to_one_log_beside_the_executable()
    {
        string logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
        // Every refusal in this collection appends to the same daily file, so the folder starts
        // empty: the one file asserted below is the one this test caused.
        foreach (string stale in LogFiles(logDirectory))
            File.Delete(stale);

        try
        {
            BootstrapHelpers.WriteConfig(BootstrapHelpers.ConfigWithoutLog(CreateDataRoot("fatal-log")));

            await AssertBootstrapFailsAsync(
                null,
                message => Assert.Contains("log.level", message, StringComparison.Ordinal));

            string produced = Assert.Single(LogFiles(logDirectory));
            Assert.Contains("log.level", File.ReadAllText(produced), StringComparison.Ordinal);
        }
        finally
        {
            foreach (string file in LogFiles(logDirectory))
                File.Delete(file);
        }
    }

    [Fact]
    public async Task Held_singleton_wins_even_over_a_missing_config()
    {
        DeleteConfig();
        // ReleaseMutex is thread-affine: acquire, hold, and release on one dedicated owner
        // thread while the async test observes the launched app's refusal.
        using var holding = new ManualResetEventSlim(false);
        using var stop = new ManualResetEventSlim(false);
        var owner = new Thread(() =>
        {
            using var held = new Mutex(initiallyOwned: true, SessionMutex.MutexName, out bool owned);
            if (owned)
            {
                holding.Set();
                stop.Wait();
                held.ReleaseMutex();
            }
        });
        owner.Start();
        try
        {
            Assert.True(holding.Wait(TimeSpan.FromSeconds(10)), "The owner thread never held the mutex.");
            using var desktop = DesktopSession.Create();
            using var app = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory);
            string message = await app.ReadStdErrLineAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(SessionMutex.AlreadyRunningMessage, message);
        }
        finally
        {
            stop.Set();
            owner.Join(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Second_instance_is_refused_while_first_runs()
    {
        string dataRoot = CreateDataRoot("second-instance");
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(dataRoot));

        using var desktop = DesktopSession.Create();
        using var first = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory);
        await first.AssertAliveAfterAsync(TimeSpan.FromSeconds(5));
        Assert.False(BootstrapHelpers.CanOpenLockExclusively(dataRoot), "The first instance does not hold the DATA lock.");

        using var second = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory);
        string message = await second.ReadStdErrLineAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(SessionMutex.AlreadyRunningMessage, message);
        await first.AssertAliveAfterAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Leftover_lock_file_neither_blocks_nor_is_deleted()
    {
        string dataRoot = CreateDataRoot("leftover-lock");
        string lockPath = Path.Combine(dataRoot, ".stonetext.lock");
        File.WriteAllText(lockPath, "leftover from a crash");
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(dataRoot));

        using var desktop = DesktopSession.Create();
        using (var app = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory))
        {
            await app.AssertAliveAfterAsync(TimeSpan.FromSeconds(5));
        }

        Assert.True(File.Exists(lockPath));
    }

    [Fact]
    public async Task Crash_releases_both_handles_and_relaunch_succeeds()
    {
        string dataRoot = CreateDataRoot("crash-release");
        BootstrapHelpers.WriteConfig(BootstrapHelpers.ValidConfig(dataRoot));

        using var desktop = DesktopSession.Create();
        using (var app = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory))
        {
            await app.AssertAliveAfterAsync(TimeSpan.FromSeconds(5));
            Assert.False(BootstrapHelpers.CanOpenLockExclusively(dataRoot), "DATA lock is not held by the running app.");
            app.Process.Kill(entireProcessTree: true);
            await app.Process.WaitForExitAsync();
        }

        Assert.True(BootstrapHelpers.CanOpenLockExclusively(dataRoot), "The DATA lock survived the crash.");

        using (var relaunched = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: _caseDirectory))
        {
            await relaunched.AssertAliveAfterAsync(TimeSpan.FromSeconds(5));
            Assert.False(BootstrapHelpers.CanOpenLockExclusively(dataRoot), "Relaunched app does not hold the DATA lock.");
        }

        Assert.True(BootstrapHelpers.CanOpenLockExclusively(dataRoot), "The DATA lock survived the clean exit.");
    }

    /// <summary>
    /// Ownership, not existence, decides refusal: a second process may hold an open unowned
    /// handle on the named mutex, and the mutex surviving via that handle after the first
    /// instance releases must not refuse the next instance.
    /// </summary>
    [Fact]
    public void Unowned_open_handle_in_another_process_is_not_a_running_instance()
    {
        (string hostPath, string childDllPath) = WorkflowChildFixture.EnsureBuilt();
        string sentinel = Path.Combine(_caseDirectory, "open.sentinel");
        using var desktop = DesktopSession.Create();
        // The keeper holds the name before the first instance exists, so the child can open its
        // own unowned handle and stay alive across the ownership handover below.
        using var keeper = new Mutex(initiallyOwned: false, SessionMutex.MutexName);
        using var opener = desktop.Launch(
            hostPath,
            arguments: $"exec \"{childDllPath}\" open-mutex \"{sentinel}\"",
            workingDirectory: _caseDirectory);
        WaitForSentinel(sentinel, opener);

        SessionMutex first = SessionMutex.Acquire();
        first.Dispose();

        // The named mutex survives through the child's open unowned handle, but nobody owns it:
        // the next instance must acquire instead of reporting another copy as running.
        using SessionMutex second = SessionMutex.Acquire();
    }

    /// <summary>
    /// A crashed owner hands ownership to the next acquirer: with another process keeping the
    /// named mutex alive, a holder killed without releasing leaves an abandoned mutex, and the
    /// next instance acquires it instead of reporting another copy as running.
    /// </summary>
    [Fact]
    public void Crashed_owner_leaves_an_abandoned_mutex_that_the_next_instance_acquires()
    {
        (string hostPath, string childDllPath) = WorkflowChildFixture.EnsureBuilt();
        string sentinel = Path.Combine(_caseDirectory, "held.sentinel");
        // A mere open unowned handle here keeps the named mutex alive after the child dies,
        // which is the shape of a crash while any StoneText component holds the handle.
        using var keeper = new Mutex(initiallyOwned: false, SessionMutex.MutexName);
        using var desktop = DesktopSession.Create();
        using var holder = desktop.Launch(
            hostPath,
            arguments: $"exec \"{childDllPath}\" hold-mutex \"{sentinel}\"",
            workingDirectory: _caseDirectory);
        WaitForSentinel(sentinel, holder);

        holder.Process.Kill(entireProcessTree: true);
        holder.Process.WaitForExit(30_000);
        Assert.True(holder.Process.HasExited);

        using SessionMutex acquired = SessionMutex.Acquire();
    }

    private static void WaitForSentinel(string sentinel, AppProcess child)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(sentinel))
                return;
            if (child.Process.HasExited)
            {
                string stderr = child.DrainStdErrAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                Assert.Fail($"Mutex child exited early with code {child.Process.ExitCode}: {stderr}");
            }

            Thread.Sleep(50);
        }

        Assert.Fail("Mutex child never signalled its sentinel file.");
    }

    private static async Task AssertBootstrapFailsAsync(
        string? dataRoot,
        params Action<string>[] assertions)
    {
        using var desktop = DesktopSession.Create();
        using var app = desktop.Launch(BootstrapHelpers.AppExePath, workingDirectory: WorkPaths.TestRunRoot);
        string message = await app.ReadStdErrLineAsync(TimeSpan.FromSeconds(20));
        foreach (Action<string> assertion in assertions)
            assertion(message);

        if (dataRoot is not null)
            Assert.False(Directory.Exists(Path.Combine(dataRoot, "work")));
    }

    private string CreateDataRoot(string label)
    {
        string dataRoot = Path.Combine(_caseDirectory, label, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string[] LogFiles(string directory) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, "stonetext-*.log") : [];

    private static void DeleteConfig()
    {
        if (File.Exists(BootstrapHelpers.ConfigPath))
            File.Delete(BootstrapHelpers.ConfigPath);
    }

    private static void DenyWrites(string directory)
    {
        DirectoryInfo info = new(directory);
        DirectorySecurity security = info.GetAccessControl();
        security.AddAccessRule(MakeDenyRule());
        info.SetAccessControl(security);
    }

    private static void AllowWrites(string directory)
    {
        DirectoryInfo info = new(directory);
        DirectorySecurity security = info.GetAccessControl();
        security.RemoveAccessRule(MakeDenyRule());
        info.SetAccessControl(security);
    }

    private static System.Security.AccessControl.FileSystemAccessRule MakeDenyRule() =>
        new(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.Write |
            System.Security.AccessControl.FileSystemRights.CreateFiles |
            System.Security.AccessControl.FileSystemRights.CreateDirectories |
            System.Security.AccessControl.FileSystemRights.AppendData,
            System.Security.AccessControl.AccessControlType.Deny);
}
