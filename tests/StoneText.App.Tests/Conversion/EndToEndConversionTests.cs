using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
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
[Trait("Tier", "Integration")]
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
        string workRoot = ready.Tree.Root;
        byte[]? snapshotAtFinalized = null;
        string[]? partsAtFinalized = null;
        var progress = new InlineProgress(report =>
        {
            if (report.Stage != "finalized")
                return;
            snapshotAtFinalized = File.ReadAllBytes(ConversionWorkTree.Open(workRoot).Snapshot);
            partsAtFinalized = Directory.GetFiles(
                    ConversionWorkTree.Open(workRoot).Native, "*.mp3")
                .Select(ConversionTestSupport.Sha256OfFile)
                .Order(StringComparer.Ordinal)
                .ToArray();
        });

        // The conversion must run from its frozen checkpoint: neither the EPUB nor the analysis
        // files exist when it starts. The EPUB is kept aside only so the last step can re-import.
        string preservedEpub = Path.Combine(caseDirectory, "preserved.epub");
        File.Copy(ready.EpubPath, preservedEpub);
        File.Delete(ready.EpubPath);
        Directory.Delete(ConversionWorkTree.Open(workRoot).AnalysisDirectory, recursive: true);

        await workflow.StartConversionAsync(CancellationToken.None, progress);

        ConversionStatus status = workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(10, status.CompletedChunks);
        Assert.Equal(10, status.TotalChunks);
        Assert.Equal(2, status.CompletedParts);
        Assert.Equal(2, status.TotalParts);

        // The frozen checkpoint and the ten pinned-format native chunks existed at the moment
        // the run reported finalized; the cleanup then removed them with the rest of the tree.
        Assert.NotNull(snapshotAtFinalized);
        using (JsonDocument snapshot = JsonDocument.Parse(snapshotAtFinalized!))
        {
            Assert.Equal(10, snapshot.RootElement.GetProperty("chunks").GetArrayLength());
            // The Edge worker bundle names the revision the Edge section froze, and the book-wide
            // package revision is the distinct join of the participating sections' revisions — the
            // offline provider the fallback rows use contributes its own.
            JsonElement[] sections = [.. snapshot.RootElement
                .GetProperty("synthesis").GetProperty("providers").EnumerateArray()];
            JsonElement edge = sections.Single(
                section => section.GetProperty("provider_id").GetString() == EdgeProvider.ProviderId);
            Assert.Equal("fixture-edge-tts 1.0", edge.GetProperty("package_revision").GetString());
            Assert.Equal(
                string.Join(
                    "+",
                    sections.Select(section => section.GetProperty("package_revision").GetString()!)
                        .Distinct(StringComparer.Ordinal)),
                snapshot.RootElement.GetProperty("revisions").GetProperty("package").GetString());
        }
        Assert.Equal(10, partsAtFinalized!.Length);
        Assert.False(Directory.Exists(workRoot));

        // Only the two parts and both metadata copies remain under the books root. Byte identity
        // of the two copies is proven by
        // FinalizationRecoveryTests.A_blocked_metadata_copy_keeps_the_other_copy_and_resume_writes_only_the_missing_one.
        string folderName = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string folder = Path.Combine(booksParent, folderName);
        Assert.Equal(
            ["000100.opus", "000200.opus", folderName + ".json"],
            Directory.GetFileSystemEntries(folder)
                .Select(path => Path.GetFileName(path)!)
                .Order(StringComparer.Ordinal)
                .ToArray());
        Assert.True(File.Exists(BookOutput.AudioMetadataPath(booksParent, folderName)));
        Assert.True(File.Exists(BookOutput.ParentMetadataPath(booksParent, folderName)));

        // A fresh import is the only way to start another book, and it works.
        Assert.NotNull(workflow.Import(preservedEpub));
        Assert.Equal(ConversionPhase.Idle, workflow.ReadSnapshot().Conversion.Phase);
    }
}
