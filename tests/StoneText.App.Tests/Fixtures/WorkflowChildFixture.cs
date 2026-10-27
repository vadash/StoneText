using System.Diagnostics;
using System.Text;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;

namespace StoneText.App.Tests.Fixtures;

/// <summary>
/// A small console program, materialized under the disposable .work root and rebuilt only
/// when its generated sources or the referenced app code change, that drives the public
/// workflow and session-mutex seam from a separate real process:
/// it can import one EPUB repeatedly (tests terminate it mid-flight) and it can hold or merely
/// open the session mutex. It references the app project through the normal public API — no
/// production flag or hook is involved — and leaves no build or runtime artifact outside .work.
/// </summary>
internal static class WorkflowChildFixture
{
    private static readonly object Gate = new();
    private static string? _hostPath;
    private static string? _childDllPath;

    /// <summary>The dotnet host running this test assembly, and the built child DLL to exec.</summary>
    public static (string HostPath, string ChildDllPath) EnsureBuilt()
    {
        lock (Gate)
        {
            if (_hostPath is not null && _childDllPath is not null)
                return (_hostPath, _childDllPath);

            string root = Path.Combine(WorkPaths.TestRunRoot, "workflow-child");
            string projectDirectory = Path.Combine(root, "child");
            string projectPath = Path.Combine(projectDirectory, "StoneText.TestChild.csproj");
            // Generated sources are rewritten only when their content changes, so unchanged
            // files keep their mtimes and MSBuild's up-to-date check turns the next run into
            // an incremental no-op instead of a from-scratch rebuild.
            WriteIfChanged(projectPath, ProjectFile.Replace("$appProject$", AppProjectPath));
            WriteIfChanged(Path.Combine(projectDirectory, "Directory.Build.props"), PropsFile);
            WriteIfChanged(Path.Combine(projectDirectory, "Program.cs"), ProgramFile);

            // Contained tool environment: build caches stay in the cache root and temp stays in
            // the scratch root, regardless of the ambient environment the test host happens to
            // run in.
            var start = new ProcessStartInfo
            {
                FileName = HostPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(projectPath);
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("Debug");
            start.ArgumentList.Add("--nologo");
            foreach ((string key, string value) in ContainedEnvironment)
                start.EnvironmentVariables[key] = value;

            using var build = Process.Start(start)!;
            // Both pipes must drain concurrently: reading stdout to EOF before touching stderr
            // deadlocks the moment the child fills the stderr buffer while we are still blocked
            // on stdout (observed as a hung dotnet build with an idle testhost).
            var stdoutTask = build.StandardOutput.ReadToEndAsync();
            var stderrTask = build.StandardError.ReadToEndAsync();
            if (!build.WaitForExit(300_000))
            {
                try { build.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new InvalidOperationException(
                    $"Test child build did not finish within its 300s deadline and was terminated.");
            }
            string output = stdoutTask.GetAwaiter().GetResult() + stderrTask.GetAwaiter().GetResult();
            if (build.ExitCode != 0)
                throw new InvalidOperationException($"Test child build failed:\n{output}");

            _childDllPath = Directory.GetFiles(
                    Path.Combine(projectDirectory, "bin"),
                    "StoneText.TestChild.dll",
                    SearchOption.AllDirectories)
                .Single();
            _hostPath = HostPath;
            return (_hostPath, _childDllPath);
        }
    }

    /// <summary>
    /// The dotnet host used to exec the child. The test assembly itself usually runs inside
    /// testhost.exe, so resolve the SDK host explicitly: the running process when it is dotnet,
    /// DOTNET_ROOT when set, otherwise the PATH entry the SDK runner itself uses.
    /// </summary>
    private static string HostPath
    {
        get
        {
            string processPath = Environment.ProcessPath ?? string.Empty;
            if (Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                return processPath;
            string? dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (dotnetRoot is not null && File.Exists(Path.Combine(dotnetRoot, "dotnet.exe")))
                return Path.Combine(dotnetRoot, "dotnet.exe");
            return "dotnet";
        }
    }

    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && File.ReadAllText(path) == content)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string AppProjectPath => Path.Combine(
        WorkPaths.RepoRoot, "src", "StoneText.App", "StoneText.App.csproj");

    private static Dictionary<string, string> ContainedEnvironment
    {
        get
        {
            string temp = Path.Combine(WorkPaths.ScratchRoot, "tmp", "tests");
            string packages = Path.Combine(WorkPaths.CacheRoot, "nuget");
            string cliHome = Path.Combine(WorkPaths.CacheRoot, "dotnet-home");
            Directory.CreateDirectory(temp);
            Directory.CreateDirectory(packages);
            Directory.CreateDirectory(cliHome);
            return new(StringComparer.Ordinal)
            {
                ["TEMP"] = temp,
                ["TMP"] = temp,
                ["NUGET_PACKAGES"] = packages,
                ["DOTNET_CLI_HOME"] = cliHome,
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                ["DOTNET_NOLOGO"] = "1",
            };
        }
    }

    private const string ProjectFile = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net10.0-windows</TargetFramework>
            <UseWPF>true</UseWPF>
          </PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="$appProject$" />
          </ItemGroup>
        </Project>
        """;

    /// <summary>
    /// Output paths must be set before Microsoft.Common.props is imported, so the generated
    /// Directory.Build.props (nearest match walking up from the child project) keeps every
    /// artifact beside the generated project in the case directory under the scratch root.
    /// </summary>
    private const string PropsFile = """
        <Project>
          <PropertyGroup>
            <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)obj/</BaseIntermediateOutputPath>
            <MSBuildProjectExtensionsPath>$(BaseIntermediateOutputPath)</MSBuildProjectExtensionsPath>
            <BaseOutputPath>$(MSBuildThisFileDirectory)bin/</BaseOutputPath>
          </PropertyGroup>
        </Project>
        """;

    private const string ProgramFile = """
        using System;
        using System.IO;
        using System.Threading;
        using StoneText.App.Analysis;
        using StoneText.App.Edge;
        using StoneText.App.ProcessControl;
        using StoneText.App.Speech;
        using StoneText.App.Workflow;

        namespace StoneText.TestChild;

        public static class Program
        {
            public static int Main(string[] args)
            {
                switch (args[0])
                {
                    case "import":
                        ImportLoop(args[1], args[2], int.Parse(args[3]));
                        return 0;
                    case "own-worker":
                        OwnWorker(args[1], args[2], args[3], args[4], args[5]);
                        return 0;
                    case "hold-mutex":
                        using (SessionMutex mutex = SessionMutex.Acquire())
                        {
                            File.WriteAllText(args[1], "held");
                            Thread.Sleep(Timeout.Infinite);
                        }

                        return 0;
                    case "open-mutex":
                        using (var handle = Mutex.OpenExisting(SessionMutex.MutexName))
                        {
                            File.WriteAllText(args[1], "open");
                            Thread.Sleep(Timeout.Infinite);
                        }

                        return 0;
                    default:
                        Console.Error.WriteLine($"Unknown mode '{args[0]}'.");
                        return 2;
                }
            }

            private static void ImportLoop(string dataRoot, string epubPath, int count)
            {
                var workflow = new BookWorkflow(dataRoot, new UnusedEdgeProvider());
                for (int index = 1; index <= count; index++)
                    workflow.Import(epubPath);
            }

            // Import-only child: Edge is never exercised, but the public workflow constructor
            // still takes a provider. This one refuses loudly if a path ever reaches it.
            private sealed class UnusedEdgeProvider : ITtsProvider
            {
                public TtsProviderDescription Describe() => new(
                    EdgeProvider.ProviderId,
                    OnlineRequired: true,
                    EdgeProvider.ChunkLimitCharacters,
                    UsableConcurrency: EdgeProvider.MaxUsableConcurrency,
                    SupportedControls: [],
                    Available: true,
                    AvailabilityReason: null);

                public TtsCatalogResult Catalog(CancellationToken cancellation) =>
                    throw new NotSupportedException("The child import process does not use Edge.");

                public TtsSynthesisResult Synthesize(
                    TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
                    throw new NotSupportedException("The child import process does not use Edge.");
            }

            // Runs one worker through the real client inside a fresh kill-on-close job, reports the
            // worker pid, then sleeps so the test can kill this owner process mid-run.
            private static void OwnWorker(string python, string script, string resultFile, string pidFile, string stderrFile)
            {
                using JobObject job = JobObject.CreateKillOnClose();
                var client = new BookNlpWorkerClient(job);
                string caseDirectory = Path.GetDirectoryName(resultFile)!;
                string tempDirectory = Path.Combine(caseDirectory, "tmp");
                Directory.CreateDirectory(tempDirectory);
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        client.Run(new StoneText.App.Analysis.WorkerRunOptions
                        {
                            PythonExecutable = python,
                            WorkerScript = script,
                            WorkerArguments = "--mode slow-result",
                            WorkingDirectory = caseDirectory,
                            ChildEnvironment = new System.Collections.Generic.Dictionary<string, string>
                            {
                                ["TEMP"] = tempDirectory,
                                ["TMP"] = tempDirectory,
                            },
                            InputFile = Path.Combine(caseDirectory, "input.json"),
                            OutputDirectory = caseDirectory,
                            ResultFile = resultFile,
                            ModelsRoot = caseDirectory,
                            HandshakeTimeout = TimeSpan.FromSeconds(60),
                            TotalTimeout = TimeSpan.FromMinutes(10),
                        }, CancellationToken.None);
                    }
                    catch (Exception error)
                    {
                        File.AppendAllText(stderrFile, error.ToString());
                    }
                });
                Thread.Sleep(1500);
                File.WriteAllText(pidFile, client.CurrentWorkerProcessId.ToString());
                Thread.Sleep(Timeout.Infinite);
            }
        }
        """;
}
