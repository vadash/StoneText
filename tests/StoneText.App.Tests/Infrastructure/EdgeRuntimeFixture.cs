using System.Security.Cryptography;
using System.Text;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Stages the Edge worker's embeddable interpreter plus the vendored, patched edge-tts package
/// tree produced by build/Invoke-WorkerBundle.ps1. The vendored tree is the production bundle
/// output; the pinned interpreter is the same artifact the bundle build downloads. If the
/// bundle is absent the prerequisite is named, nothing is fetched.
/// </summary>
internal static class EdgeRuntimeFixture
{
    private static readonly object Gate = new();
    private static (string PythonExecutable, string WorkerScript, string PackagesRoot)? _staged;

    public static (string PythonExecutable, string WorkerScript, string PackagesRoot) EnsureStaged()
    {
        lock (Gate)
        {
            if (_staged is not null)
                return _staged.Value;

            string bundlePackages = Path.Combine(WorkPaths.ScratchRoot, "worker-bundle", "runtime", "edge", "packages");
            if (!Directory.Exists(Path.Combine(bundlePackages, "edge_tts")))
            {
                throw new InvalidOperationException(
                    $"The vendored Edge worker runtime is not staged: {bundlePackages} is missing. "
                    + "Run build/Invoke-WorkerBundle.ps1 once to acquire the pinned Edge assets into .work/scratch.");
            }

            string runtime = Path.Combine(WorkPaths.TestRunRoot, "edge-runtime");
            string python = Path.Combine(runtime, "python.exe");
            if (!File.Exists(python))
            {
                string zipPath = Path.Combine(WorkPaths.CacheRoot, "downloads", WorkerRuntimeFixture.PinnedInterpreterZip);
                if (!File.Exists(zipPath))
                {
                    throw new InvalidOperationException(
                        $"The pinned worker interpreter is not staged: {zipPath} is missing. "
                        + "Run build/Invoke-WorkerBundle.ps1 once to acquire the pinned build-time assets into .work/cache.");
                }
                byte[] hash = SHA256.HashData(File.ReadAllBytes(zipPath));
                string actual = Convert.ToHexStringLower(hash);
                if (actual != WorkerRuntimeFixture.PinnedInterpreterSha256)
                    throw new InvalidOperationException($"Pinned interpreter hash mismatch: expected {WorkerRuntimeFixture.PinnedInterpreterSha256}, found {actual}.");
                Directory.CreateDirectory(runtime);
                System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, runtime, overwriteFiles: true);
                // The runtime stays isolated: stdlib zip, this directory, the vendored packages
                // path; no "import site", no ambient resolution. The worker script directory is
                // added by worker.py itself.
                File.WriteAllText(Path.Combine(runtime, "python312._pth"), "python312.zip\n.\npackages\n", new UTF8Encoding(false));
            }

            // Packages and worker scripts are refreshed in place only when their sources
            // changed; unchanged runs re-copy nothing, and SyncTree also deletes staged
            // files a rebuilt bundle no longer ships.
            string packages = Path.Combine(runtime, "packages");
            StagedCopy.SyncTree(bundlePackages, packages);

            string scripts = Path.Combine(runtime, "scripts");
            Directory.CreateDirectory(scripts);
            foreach (string source in Directory.GetFiles(Path.Combine(WorkPaths.RepoRoot, "workers", "edge"), "*.py"))
                StagedCopy.CopyFile(source, Path.Combine(scripts, Path.GetFileName(source)));
            // The worker imports protocol.py from its own script directory; the single shared
            // source is staged under that name.
            StagedCopy.CopyFile(
                Path.Combine(WorkPaths.RepoRoot, "workers", "shared", "protocol.py"),
                Path.Combine(scripts, "protocol.py"));

            _staged = (python, Path.Combine(scripts, "worker.py"), packages);
            return _staged.Value;
        }
    }

}
