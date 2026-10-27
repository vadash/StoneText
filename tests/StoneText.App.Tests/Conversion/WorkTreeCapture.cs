using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// A copy of one conversion's work tree, taken at a chosen progress report — the
/// <c>"finalized"</c> report is the last moment the tree exists — so a test can assert the durable
/// facts the run proved and can put the pre-cleanup tree back when it needs a real unfinished pair.
/// The copy lives under the test's own directory and is removed with it.
/// </summary>
internal sealed class WorkTreeCapture : IDisposable
{
    private bool _captured;

    public WorkTreeCapture(string source, string copyRoot)
    {
        Source = source;
        CopyRoot = copyRoot;
    }

    public string Source { get; }

    /// <summary>The captured copy's root; paths inside it mirror the work tree's own.</summary>
    public string CopyRoot { get; }

    public bool Captured => _captured;

    /// <summary>Progress that copies the work tree aside the first time the run reports finalized.</summary>
    public IProgress<ConversionProgress> AtFinalized => At("finalized");

    /// <summary>Progress that copies the work tree aside at the given stage report.</summary>
    public IProgress<ConversionProgress> At(string stage) => new InlineProgress(report =>
    {
        if (report.Stage == stage)
            Capture();
    });

    /// <summary>Copies the work tree aside once; later reports change nothing.</summary>
    public void Capture()
    {
        if (_captured)
            return;
        CopyDirectory(Source, CopyRoot);
        _captured = true;
    }

    /// <summary>Copies the captured tree back into a work root so discovery offers it again.</summary>
    public void Restore(string workRoot)
    {
        Assert.True(_captured, "The work tree was never captured.");
        if (Directory.Exists(workRoot))
            Directory.Delete(workRoot, recursive: true);
        CopyDirectory(CopyRoot, workRoot);
    }

    /// <summary>Removes the captured copy; a case directory is disposable test scratch.</summary>
    public void Dispose()
    {
        if (Directory.Exists(CopyRoot))
            Directory.Delete(CopyRoot, recursive: true);
    }

    /// <summary>A path inside the captured copy, given the work-tree-relative segments.</summary>
    public string PathOf(params string[] relativeSegments) =>
        Path.Combine([CopyRoot, .. relativeSegments]);

    /// <summary>Copies every file of one tree into another, creating the folders it needs.</summary>
    public static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}

/// <summary>
/// A finalized conversion retained on disk. Finalization is only observable inside the run now
/// that cleanup follows it, so this fixture copies the work tree aside at the <c>"finalized"</c>
/// report of a real run and restores it, leaving a valid finalized pair under the work parent.
/// A marker-only variant then removes the snapshot and the disposable areas, which is exactly the
/// state a crash that deleted them first leaves behind.
/// </summary>
internal static class FinalizedConversion
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    public static Task<WorkTreeCapture> RetainAsync(ReadyWorkflow ready, bool markerOnly = false) =>
        RetainAsync(ready, markerOnly, atFinalized: null);

    /// <summary>
    /// Runs the ready book to completion while keeping its finalized tree, then restores that tree
    /// so the same data root again offers a finalized conversion. <paramref name="atFinalized"/>
    /// runs synchronously at the report, which is the only moment the retained tree and the
    /// committed outputs can be read together.
    /// </summary>
    public static async Task<WorkTreeCapture> RetainAsync(
        ReadyWorkflow ready, bool markerOnly, Action? atFinalized)
    {
        var capture = new WorkTreeCapture(
            ready.WorkRoot, Path.Combine(Path.GetDirectoryName(ready.DataRoot)!, "captured-finalized"));
        var observer = new InlineProgress(report =>
        {
            if (report.Stage == "finalized")
                atFinalized?.Invoke();
        });
        await ready.Workflow.StartConversionAsync(
            CancellationToken.None,
            new ProgressChain(capture.AtFinalized, observer)).WaitAsync(Wait);
        Assert.True(capture.Captured, "The run never reported finalized.");
        capture.Restore(ready.WorkRoot);
        if (!markerOnly)
            return capture;

        File.Delete(Path.Combine(ready.WorkRoot, "snapshot.json"));
        foreach (string area in new[] { "analysis", "preview" })
        {
            string path = Path.Combine(ready.WorkRoot, area);
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        return capture;
    }

    /// <summary>Forwards one report to two progresses, in order.</summary>
    private sealed class ProgressChain(IProgress<ConversionProgress> first, IProgress<ConversionProgress> second)
        : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value)
        {
            first.Report(value);
            second.Report(value);
        }
    }
}
