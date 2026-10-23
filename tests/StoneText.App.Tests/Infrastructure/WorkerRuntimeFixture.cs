using System.Security.Cryptography;
using System.Text;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Stages the pinned embeddable CPython interpreter and the real worker scripts for the
/// deterministic worker-process tests. The interpreter zip is the same pinned artifact the
/// worker bundle build downloads; if it is absent the prerequisite is named, nothing is fetched.
/// </summary>
internal static class WorkerRuntimeFixture
{
    public const string PinnedInterpreterZip = "python-3.12.10-embed-amd64.zip";
    public const string PinnedInterpreterSha256 = "4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3";

    private static readonly object Gate = new();
    private static string? _pythonExecutable;
    private static string? _scriptsDirectory;

    public static (string PythonExecutable, string ScriptsDirectory) EnsureStaged()
    {
        lock (Gate)
        {
            if (_pythonExecutable is not null && _scriptsDirectory is not null)
                return (_pythonExecutable, _scriptsDirectory);

            string downloads = Path.Combine(WorkPaths.WorkRoot, "downloads");
            string zipPath = Path.Combine(downloads, PinnedInterpreterZip);
            if (!File.Exists(zipPath))
            {
                throw new InvalidOperationException(
                    $"The pinned worker interpreter is not staged: {zipPath} is missing. "
                    + "Run build/Invoke-WorkerBundle.ps1 once to acquire the pinned build-time assets into .work.");
            }
            byte[] hash = SHA256.HashData(File.ReadAllBytes(zipPath));
            string actual = Convert.ToHexStringLower(hash);
            if (actual != PinnedInterpreterSha256)
                throw new InvalidOperationException($"Pinned interpreter hash mismatch: expected {PinnedInterpreterSha256}, found {actual}.");

            string runtime = Path.Combine(WorkPaths.TestRunRoot, "worker-runtime");
            string python = Path.Combine(runtime, "python.exe");
            if (!File.Exists(python))
            {
                Directory.CreateDirectory(runtime);
                System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, runtime, overwriteFiles: true);
                // Fixture scripts are stdlib-only; the runtime stays isolated with no site or paths.
                File.WriteAllText(Path.Combine(runtime, "python312._pth"), "python312.zip\n.\n", new UTF8Encoding(false));
            }

            // Worker and fixture scripts are refreshed in place only when their sources
            // changed, so an unchanged run re-copies nothing while edits still propagate.
            string scripts = Path.Combine(runtime, "scripts");
            Directory.CreateDirectory(scripts);
            foreach (string source in Directory.GetFiles(Path.Combine(WorkPaths.RepoRoot, "workers", "booknlp"), "*.py"))
                StagedCopy.CopyFile(source, Path.Combine(scripts, Path.GetFileName(source)));
            // The edge fixture must speak the edge protocol module, not the booknlp one that
            // owns the generic name "protocol.py" in this shared scripts directory.
            StagedCopy.CopyFile(
                Path.Combine(WorkPaths.RepoRoot, "workers", "edge", "protocol.py"),
                Path.Combine(scripts, "edge_protocol.py"));
            foreach (string source in Directory.GetFiles(Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "workers"), "*.py"))
                StagedCopy.CopyFile(source, Path.Combine(scripts, Path.GetFileName(source)));

            _pythonExecutable = python;
            _scriptsDirectory = scripts;
            return (_pythonExecutable, _scriptsDirectory);
        }
    }
}
