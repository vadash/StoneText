using System.Diagnostics;
using System.Text;
using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.BookProcessing;

public sealed class CalibreToolsTests
{
    [Fact]
    public void Resolve_finds_the_bundled_converter()
    {
        string root = WorkPaths.NewCaseDirectory("calibre-resolve");
        string executable = Path.Combine(root, "runtime", "calibre", "ebook-convert.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "fixture");

        CalibreTools tools = CalibreTools.Resolve(root);

        Assert.Equal(executable, tools.EbookConvertPath);
        Assert.Equal(executable, ApplicationFolder.Open(root).ResolveCalibre().EbookConvertPath);
    }

    [Fact]
    public void Resolve_names_the_missing_bundled_converter()
    {
        string root = WorkPaths.NewCaseDirectory("calibre-missing");
        string executable = Path.Combine(root, "runtime", "calibre", "ebook-convert.exe");

        CalibreUnavailableException failure = Assert.Throws<CalibreUnavailableException>(() =>
            CalibreTools.Resolve(root));

        Assert.Contains(executable, failure.Message);
    }

    [Fact]
    public void Import_converts_once_with_canonical_options_and_contained_environment()
    {
        const string text = "Chapter 1\n\nHello 😀.\n";
        var arranged = ArrangeFixture(text, "\tDetected chapter: Chapter 1\n");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt"), result.TextPath);
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "chapters.json"), result.ChapterIndexPath);
        Assert.Equal(text, result.Text);
        Assert.Equal(Encoding.UTF8.GetBytes(text), File.ReadAllBytes(result.TextPath));
        CalibreChapter chapter = Assert.Single(result.Chapters);
        Assert.Equal("Chapter 1", chapter.Title);
        Assert.Equal(text, chapter.Text);

        using (JsonDocument index = JsonDocument.Parse(File.ReadAllText(result.ChapterIndexPath)))
        {
            Assert.Equal(1, index.RootElement.GetProperty("schema_version").GetInt32());
            JsonElement entry = Assert.Single(index.RootElement.GetProperty("chapters").EnumerateArray());
            Assert.Equal(0, entry.GetProperty("spine_index").GetInt32());
            Assert.Equal("Chapter 1", entry.GetProperty("title").GetString());
            Assert.Equal(0, entry.GetProperty("start").GetInt32());
            Assert.Equal(text.Length, entry.GetProperty("length").GetInt32());
        }
        JsonElement capture = ReadCapture(arranged.WorkDirectory);
        Assert.Equal(new[]
        {
            arranged.InputPath,
            result.TextPath,
            "--txt-output-formatting=plain",
            "--max-line-length=0",
            "--newline=unix",
        }, capture.GetProperty("arguments").EnumerateArray().Select(value => value.GetString()).ToArray());
        JsonElement environment = capture.GetProperty("environment");
        Assert.Equal("EN", environment.GetProperty("CALIBRE_OVERRIDE_LANG").GetString());
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "config"),
            environment.GetProperty("CALIBRE_CONFIG_DIRECTORY").GetString());
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "temp"),
            environment.GetProperty("CALIBRE_TEMP_DIR").GetString());
        Assert.Equal(environment.GetProperty("CALIBRE_TEMP_DIR").GetString(), environment.GetProperty("TEMP").GetString());
        Assert.Equal(environment.GetProperty("CALIBRE_TEMP_DIR").GetString(), environment.GetProperty("TMP").GetString());
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre"), capture.GetProperty("workingDirectory").GetString());
    }

    [Fact]
    public void Import_reads_only_english_detected_chapter_lines()
    {
        var arranged = ArrangeFixture(
            "Right\nBody.",
            "Kapitel erkannt: Wrong\nDetected chapter: Right\n");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Equal("Right", Assert.Single(result.Chapters).Title);
    }

    [Fact]
    public void Import_rejects_conversion_failure_and_deletes_partial_output()
    {
        string noise = new('x', 20_000);
        var arranged = ArrangeFixture("partial", stderr: noise, exitCode: 7);
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportException failure = Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));

        Assert.Equal(8192, failure.Diagnostics.Length);
        Assert.False(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt")));
    }

    [Fact]
    public void Import_rejects_missing_output()
    {
        var arranged = ArrangeFixture("unused", "Detected chapter: Chapter 1\n", writeOutput: false);
        var importer = new CalibreImporter(arranged.Tools);

        Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));
    }

    [Fact]
    public void Import_rejects_malformed_chapter_output_and_deletes_it()
    {
        var arranged = ArrangeFixture("Chapter 1\nBody.", "Detected chapter: Missing\n");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportException failure = Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));

        Assert.IsType<CalibreTextException>(failure.InnerException);
        Assert.False(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt")));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x41 })]
    [InlineData(new byte[] { 0x41, 0x0D, 0x0A })]
    public void Import_rejects_non_canonical_output_bytes_and_deletes_them(byte[] outputBytes)
    {
        var arranged = ArrangeFixture("unused", "Detected chapter: A\n", outputBytes: outputBytes);
        var importer = new CalibreImporter(arranged.Tools);

        Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt")));
    }

    [Fact]
    public void Import_cancellation_terminates_the_converter_and_deletes_partial_output()
    {
        var arranged = ArrangeFixture("partial", sleepMilliseconds: 30_000);
        var importer = new CalibreImporter(arranged.Tools);
        string outputPath = Path.Combine(arranged.WorkDirectory, "calibre", "book.txt");
        using var cancellation = new CancellationTokenSource();
        Task run = Task.Run(() => importer.Import(arranged.InputPath, arranged.WorkDirectory, cancellation.Token));
        try
        {
            Assert.True(WaitForFile(outputPath, TimeSpan.FromSeconds(15)), "the scripted converter must create partial output");
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => run.GetAwaiter().GetResult());
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [Fact]
    public void Import_rejects_a_missing_input_before_starting_a_converter()
    {
        string root = WorkPaths.NewCaseDirectory("calibre-input-missing");
        CalibreTools tools = ScriptedCalibre.CopyTo(root);
        string workDirectory = Path.Combine(root, "work");
        var importer = new CalibreImporter(tools);

        Assert.Throws<CalibreImportException>(() =>
            importer.Import(Path.Combine(root, "missing.epub"), workDirectory, CancellationToken.None));
        Assert.False(Directory.Exists(Path.Combine(workDirectory, "calibre")));
    }

    private static (CalibreTools Tools, string InputPath, string WorkDirectory) ArrangeFixture(
        string output,
        string stdout = "",
        string stderr = "",
        int exitCode = 0,
        int sleepMilliseconds = 0,
        byte[]? outputBytes = null,
        bool writeOutput = true)
    {
        string root = WorkPaths.NewCaseDirectory("calibre-convert");
        CalibreTools tools = ScriptedCalibre.CopyTo(root);
        string inputPath = Path.Combine(root, "book.epub");
        string workDirectory = Path.Combine(root, "work area");
        Directory.CreateDirectory(workDirectory);
        var request = new Dictionary<string, object?>
        {
            ["output"] = output,
            ["stdout"] = stdout,
            ["stderr"] = stderr,
            ["exitCode"] = exitCode,
            ["sleepMilliseconds"] = sleepMilliseconds,
            ["writeOutput"] = writeOutput,
        };
        if (outputBytes is not null)
            request["outputBytesBase64"] = Convert.ToBase64String(outputBytes);
        File.WriteAllText(inputPath, JsonSerializer.Serialize(request), new UTF8Encoding(false));
        return (tools, inputPath, workDirectory);
    }

    private static JsonElement ReadCapture(string workDirectory)
    {
        string path = Path.Combine(workDirectory, "calibre", "capture.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }

    private static bool WaitForFile(string path, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < timeout)
        {
            if (File.Exists(path))
                return true;
            Thread.Sleep(10);
        }
        return File.Exists(path);
    }

    private static class ScriptedCalibre
    {
        private static readonly object Gate = new();
        private static string? _builtDirectory;

        public static CalibreTools CopyTo(string root)
        {
            lock (Gate)
            {
                EnsureBuilt();
                string destination = Path.Combine(root, "runtime", "calibre");
                Directory.CreateDirectory(destination);
                foreach (string source in Directory.GetFiles(_builtDirectory!))
                    File.Copy(source, Path.Combine(destination, Path.GetFileName(source)), overwrite: true);
                return CalibreTools.Resolve(root);
            }
        }

        private static void EnsureBuilt()
        {
            if (_builtDirectory is not null)
                return;
            string projectDirectory = Path.Combine(WorkPaths.ChildBuildRoot, "calibre-fixture");
            string projectPath = Path.Combine(projectDirectory, "CalibreFixture.csproj");
            WriteIfChanged(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>ebook-convert</AssemblyName>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """);
            WriteIfChanged(Path.Combine(projectDirectory, "Directory.Build.props"), """
                <Project>
                  <PropertyGroup>
                    <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)obj/</BaseIntermediateOutputPath>
                    <MSBuildProjectExtensionsPath>$(BaseIntermediateOutputPath)</MSBuildProjectExtensionsPath>
                    <BaseOutputPath>$(MSBuildThisFileDirectory)bin/</BaseOutputPath>
                  </PropertyGroup>
                </Project>
                """);
            WriteIfChanged(Path.Combine(projectDirectory, "Program.cs"), """
                using System.Text;
                using System.Text.Json;

                string[] arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
                string config = Environment.GetEnvironmentVariable("CALIBRE_CONFIG_DIRECTORY")!;
                string temp = Environment.GetEnvironmentVariable("CALIBRE_TEMP_DIR")!;
                Directory.CreateDirectory(config);
                Directory.CreateDirectory(temp);
                var capture = new Dictionary<string, object?>
                {
                    ["arguments"] = arguments,
                    ["workingDirectory"] = Environment.CurrentDirectory,
                    ["environment"] = new Dictionary<string, string?>
                    {
                        ["CALIBRE_OVERRIDE_LANG"] = Environment.GetEnvironmentVariable("CALIBRE_OVERRIDE_LANG"),
                        ["CALIBRE_CONFIG_DIRECTORY"] = config,
                        ["CALIBRE_TEMP_DIR"] = temp,
                        ["TEMP"] = Environment.GetEnvironmentVariable("TEMP"),
                        ["TMP"] = Environment.GetEnvironmentVariable("TMP"),
                    },
                };
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(config)!, "capture.json"),
                    JsonSerializer.Serialize(capture), new UTF8Encoding(false));

                using JsonDocument request = JsonDocument.Parse(File.ReadAllText(arguments[0]));
                JsonElement root = request.RootElement;
                if (root.GetProperty("writeOutput").GetBoolean())
                {
                    if (root.TryGetProperty("outputBytesBase64", out JsonElement bytes))
                        File.WriteAllBytes(arguments[1], Convert.FromBase64String(bytes.GetString()!));
                    else
                        File.WriteAllText(arguments[1], root.GetProperty("output").GetString()!, new UTF8Encoding(false));
                }
                Console.Write(root.GetProperty("stdout").GetString());
                Console.Error.Write(root.GetProperty("stderr").GetString());
                Thread.Sleep(root.GetProperty("sleepMilliseconds").GetInt32());
                return root.GetProperty("exitCode").GetInt32();
                """);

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
            string buildTemp = WorkPaths.ChildBuildRoot;
            Directory.CreateDirectory(buildTemp);
            start.EnvironmentVariables["TEMP"] = buildTemp;
            start.EnvironmentVariables["TMP"] = buildTemp;
            start.EnvironmentVariables["NUGET_PACKAGES"] = Path.Combine(WorkPaths.CacheRoot, "nuget");
            start.EnvironmentVariables["DOTNET_CLI_HOME"] = Path.Combine(WorkPaths.CacheRoot, "dotnet-home");
            start.EnvironmentVariables["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            start.EnvironmentVariables["DOTNET_NOLOGO"] = "1";

            using var build = Process.Start(start)!;
            Task<string> stdout = build.StandardOutput.ReadToEndAsync();
            Task<string> stderr = build.StandardError.ReadToEndAsync();
            if (!build.WaitForExit(300_000))
            {
                try { build.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new InvalidOperationException("The scripted Calibre fixture build exceeded its deadline.");
            }
            string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
            if (build.ExitCode != 0)
                throw new InvalidOperationException($"The scripted Calibre fixture build failed:\n{output}");
            _builtDirectory = Path.GetDirectoryName(Directory.GetFiles(
                Path.Combine(projectDirectory, "bin"), "ebook-convert.exe", SearchOption.AllDirectories).Single())!;
        }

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
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }
    }
}
