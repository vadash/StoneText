using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The real Start-converting path: a real fixture EPUB, a canned analysis, the real Edge provider
/// over the fixture workers, and real files on disk. Every planned chunk commits native audio and
/// its per-chunk record, the export produces both parts, finalization writes both metadata copies,
/// cleanup removes the work tree, and the conversion ends complete. The conversion needs neither
/// the source EPUB nor the analysis files once it has started.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EndToEndConversionTests
{
    [Fact]
    public async Task Converting_the_fixture_book_ends_complete_with_only_the_parts_and_both_metadata_copies()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-end-to-end");
        var routed = new RoutedProvider(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            new EdgeProvider(EdgeFixtureSupport.Options("synthesize-mp3")));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, routed, voiceIds: EdgeFixtureSupport.VoiceFor);
        BookWorkflow workflow = ready.Workflow;
        string workRoot = ready.WorkRoot;
        byte[]? snapshotAtFinalized = null;
        string[]? partsAtFinalized = null;
        var progress = new InlineProgress(report =>
        {
            if (report.Stage != "finalized")
                return;
            snapshotAtFinalized = File.ReadAllBytes(Path.Combine(workRoot, "snapshot.json"));
            partsAtFinalized = Directory.GetFiles(
                    Path.Combine(workRoot, "native"), "*.mp3")
                .Select(ConversionTestSupport.Sha256OfFile)
                .Order(StringComparer.Ordinal)
                .ToArray();
        });

        // The conversion must run from its frozen checkpoint: neither the EPUB nor the analysis
        // files exist when it starts. The EPUB is kept aside only so the last step can re-import.
        string preservedEpub = Path.Combine(caseDirectory, "preserved.epub");
        File.Copy(ready.EpubPath, preservedEpub);
        File.Delete(ready.EpubPath);
        Directory.Delete(Path.Combine(workRoot, "analysis"), recursive: true);

        await workflow.StartConversionAsync(CancellationToken.None, progress);

        ConversionStatus status = workflow.ConversionStatus;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(8, status.CompletedChunks);
        Assert.Equal(8, status.TotalChunks);
        Assert.Equal(2, status.CompletedParts);
        Assert.Equal(2, status.TotalParts);
        Assert.False(workflow.IsConversionStarted);
        Assert.Null(workflow.UnfinishedConversion);
        Assert.False(workflow.HasUnfinishedConversion);

        // The frozen checkpoint and the eight pinned-format native chunks existed at the moment
        // the run reported finalized; the cleanup then removed them with the rest of the tree.
        Assert.NotNull(snapshotAtFinalized);
        using (JsonDocument snapshot = JsonDocument.Parse(snapshotAtFinalized!))
        {
            Assert.Equal(8, snapshot.RootElement.GetProperty("chunks").GetArrayLength());
            Assert.Equal(
                "fixture-edge-tts 1.0",
                snapshot.RootElement.GetProperty("revisions").GetProperty("package").GetString());
        }
        Assert.Equal(8, partsAtFinalized!.Length);
        Assert.False(Directory.Exists(workRoot));

        // Only the two parts and both byte-identical metadata copies remain under the books root.
        string folderName = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string folder = Path.Combine(booksParent, folderName);
        Assert.Equal(
            ["000100.opus", "000200.opus", folderName + ".json"],
            Directory.GetFileSystemEntries(folder)
                .Select(path => Path.GetFileName(path)!)
                .Order(StringComparer.Ordinal)
                .ToArray());
        string audioCopy = BookOutput.AudioMetadataPath(booksParent, folderName);
        string parentCopy = BookOutput.ParentMetadataPath(booksParent, folderName);
        Assert.Equal(File.ReadAllBytes(audioCopy), File.ReadAllBytes(parentCopy));

        // A fresh import is the only way to start another book, and it works.
        Assert.NotNull(workflow.Import(preservedEpub));
        Assert.Equal(ConversionPhase.Idle, workflow.ConversionStatus.Phase);
    }
}
