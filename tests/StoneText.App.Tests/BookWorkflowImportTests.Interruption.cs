using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// A real import process killed after Calibre work starts leaves no resume records, and the next
/// reopen starts fresh.
/// </summary>
public sealed partial class BookWorkflowImportTests
{
    [Fact]
    [Trait("Tier", "Slow")]
    public async Task Killing_a_real_import_process_leaves_no_resume_records_and_reopen_starts_fresh()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("interrupt");
        string dataRoot = CreateDataRoot(caseDirectory);
        // The child fixture creates analysis/calibre and blocks, so termination reliably lands
        // while the owned import is under way without needing a real Calibre binary.
        string largeBody = string.Concat(Enumerable.Repeat("Interruption fixture sentence. ", 120_000));
        string epub = EpubBuilder.Book()
            .AddChapter("Text/big.xhtml", largeBody)
            .Build(caseDirectory, "big.epub");
        string unrelated = Path.Combine(dataRoot, "unrelated.txt");
        File.WriteAllText(unrelated, "user data");
        byte[] epubHash = Sha256(epub);

        (string hostPath, string childDllPath) = WorkflowChildFixture.EnsureBuilt();
        using var desktop = DesktopSession.Create();
        using var child = desktop.Launch(
            hostPath,
            arguments: $"exec \"{childDllPath}\" import \"{dataRoot}\" \"{epub}\" 24",
            workingDirectory: caseDirectory);

        // Wait until the child's owned Calibre work has started, then terminate the process
        // mid-flight.
        string workRoot = Path.Combine(dataRoot, "work");
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            bool conversionStarted = Directory.Exists(workRoot) && Directory
                .GetDirectories(workRoot)
                .Any(tree => Directory.Exists(Path.Combine(tree, "analysis", "calibre")));
            if (conversionStarted)
                break;
            if (child.Process.HasExited)
            {
                string stderr = await child.DrainStdErrAsync(TimeSpan.FromSeconds(2));
                Assert.Fail($"Import child exited before termination with code {child.Process.ExitCode}: {stderr}");
            }

            Thread.Sleep(50);
        }

        child.Process.Kill(entireProcessTree: true);
        child.Process.WaitForExit(30_000);
        Assert.True(child.Process.HasExited);

        // Reopening is a fresh workflow instance, exactly like relaunching the app: a fresh
        // conversion identity, no resume offer, no resumable record anywhere under the DATA root.
        ImportResult fresh = BookWorkflowFixture.Open(dataRoot).Import(epub);

        string[] preExistingTrees = Directory.GetDirectories(workRoot)
            .Select(directory => Path.GetFileName(directory)!)
            .Where(id => id != fresh.ConversionId)
            .ToArray();
        Assert.NotEmpty(preExistingTrees);
        Assert.DoesNotContain(fresh.ConversionId, preExistingTrees);
        string[] entries = Directory.EnumerateFileSystemEntries(dataRoot, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetFileName(entry)!)
            .ToArray();
        Assert.DoesNotContain("snapshot.json", entries);
        Assert.DoesNotContain("recovery.json", entries);
        // Interrupted owned work is never deleted by a reopen, and nothing nonowned was touched.
        foreach (string id in preExistingTrees)
            Assert.True(Directory.Exists(Path.Combine(workRoot, id)), $"Owned work tree {id} vanished.");
        Assert.Equal("user data", File.ReadAllText(unrelated));
        Assert.Equal(epubHash, Sha256(epub));
        Assert.Equal(
            ["analysis", "anchors", "native", "tmp"],
            Directory.GetDirectories(Path.Combine(workRoot, fresh.ConversionId))
                .Select(directory => Path.GetFileName(directory)!)
                .Order()
                .ToArray());
    }
}
