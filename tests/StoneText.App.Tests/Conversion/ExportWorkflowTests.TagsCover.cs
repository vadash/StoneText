using System.Text;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The player tags and cover the export hands the encoder: the book title as album, the author as
/// artist, the human chapter title as the part title, the whole-book part count as tracktotal,
/// and the cover image copied into the work tree at freeze and into the book folder at export.
/// The numeric file stem stays the filename and the request title, so filesystem sorting is
/// unchanged. A split chapter names its part: <c>Chapter (Part X/Y)</c>.
/// </summary>
public sealed partial class ExportWorkflowTests
{
    [Fact]
    public async Task An_export_request_carries_book_chapter_and_cover_metadata()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-tags-cover");
        bool coverExistedDuringEncode = true;
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                coverExistedDuringEncode &= request.CoverImagePath is not null
                    && File.Exists(request.CoverImagePath);
                return WriteMeasured(request);
            },
        };
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            encoder: encoder,
            bookBuilder: builder => builder
                .WithMetadata("Meta Title", "urn:uuid:meta-export-tags", author: "Meta Author")
                .AddCover("Images/cover.png", "image/png", "meta-cover-bytes")
                .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
                .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
                .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml"));

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.True(coverExistedDuringEncode, "The cover named by a request was missing at encode time.");
        PartEncodingRequest[] requests = encoder.Requests
            .OrderBy(request => request.Title, StringComparer.Ordinal).ToArray();
        Assert.Equal(["000100", "000200"], requests.Select(request => request.Title).ToArray());
        Assert.All(requests, request =>
        {
            Assert.Equal("Meta Title", request.Album);
            Assert.Equal("Meta Author", request.Artist);
            Assert.Equal("Ignored Heading", request.ChapterTitle);
            Assert.Equal(2, request.TrackTotal);
            Assert.Equal("image/png", request.CoverMediaType);
            Assert.Equal("cover.png", Path.GetFileName(request.CoverImagePath!));
        });
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));

        string outputCover = Path.Combine(ConversionTestSupport.BookFolder(ready), "cover.png");
        Assert.True(File.Exists(outputCover), "The exported book folder holds no cover image.");
        Assert.Equal(
            Encoding.UTF8.GetBytes("meta-cover-bytes"),
            File.ReadAllBytes(outputCover));
    }

    [Fact]
    public async Task A_split_chapter_part_title_names_its_part()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-tags-split");
        string workRoot = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workRoot);
        string booksParent = Path.Combine(caseDirectory, "books");
        File.WriteAllBytes(
            Path.Combine(workRoot, "cover.png"),
            Encoding.UTF8.GetBytes("split-cover-bytes"));
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0)],
            ChapterPartPlannerTests.ChunksAcross(0, 31, 54_001)) with
        {
            Book = ChapterPartPlannerTests.Snapshot(
                [ChapterPartPlannerTests.Chapter(0)],
                ChapterPartPlannerTests.ChunksAcross(0, 31, 54_001)).Book with
            {
                BookTitle = "Split Book",
                Author = "Split Author",
                CoverImagePath = "cover.png",
                CoverMediaType = "image/png",
            },
        };
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        Assert.Equal(2, plan.TotalParts);

        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) => ScriptedOpusEncoder.WritePart(request, 1.0),
        };
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(workRoot).Recovery, snapshot.ConversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var export = new ConversionExportRun(
            snapshot, plan, ConversionWorkTree.Open(workRoot), booksParent, encoder, concurrency: 1, recovery, cancellation,
            validationParallelism: 2);
        await export.RunAsync(new CommittedChunkFeed(
            CommittedChunks(snapshot, durationSeconds: 1.0),
            AsyncEnumerable.Empty<CommittedChunk>())).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(export.Failure);
        PartEncodingRequest[] requests = encoder.Requests
            .OrderBy(request => request.Title, StringComparer.Ordinal).ToArray();
        Assert.Equal(
            ["Chapter 0 (Part 1/2)", "Chapter 0 (Part 2/2)"],
            requests.Select(request => request.ChapterTitle!).ToArray());
        Assert.All(requests, request =>
        {
            Assert.Equal("Split Book", request.Album);
            Assert.Equal("Split Author", request.Artist);
            Assert.Equal(2, request.TrackTotal);
            Assert.Equal("cover.png", Path.GetFileName(request.CoverImagePath!));
        });
        Assert.True(
            File.Exists(Path.Combine(export.BookDirectory, "cover.png")),
            "The exported book folder holds no cover image.");
    }
}
