using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The M4B seams that need no process: ffmetadata chapter aggregation, the AAC part argument
/// vector, the lossless remux argument vector, work-tree part keeping with resume reuse, and
/// finalization packaging one book file beside both metadata copies.
/// </summary>
public sealed class M4bPackagerTests
{
    [Fact]
    public void Chapter_timestamps_aggregate_multi_part_chapters_into_one_marker()
    {
        IReadOnlyList<M4bChapter> chapters = M4bFfMetadata.BuildChapters(
        [
            new M4bChapterInput("Chapter One", [1.5, 2.25]),
            new M4bChapterInput("Chapter Two", [0.5]),
        ]);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(new M4bChapter("Chapter One", 0, 3750), chapters[0]);
        Assert.Equal(new M4bChapter("Chapter Two", 3750, 4250), chapters[1]);
    }

    [Fact]
    public void Ffmetadata_carries_book_tags_and_chapters_and_escapes_values()
    {
        string metadata = M4bFfMetadata.Build(new M4bBookMetadata(
            "A=B;C#D\\E\nF",
            "Some Author",
            "The Album",
            [new M4bChapter("Chapter One", 0, 3750)]));

        const string expected =
            ";FFMETADATA1\n"
            + "title=A\\=B\\;C\\#D\\\\E\\nF\n"
            + "artist=Some Author\n"
            + "album=The Album\n"
            + "[CHAPTER]\n"
            + "TIMEBASE=1/1000\n"
            + "START=0\n"
            + "END=3750\n"
            + "title=Chapter One\n";
        Assert.Equal(expected, metadata);
    }

    [Fact]
    public void Ffmetadata_omits_a_missing_artist()
    {
        string metadata = M4bFfMetadata.Build(new M4bBookMetadata(
            "Solo Book",
            null,
            "Solo Book",
            [new M4bChapter("Chapter One", 0, 1250)]));

        Assert.DoesNotContain("artist=", metadata, StringComparison.Ordinal);
        Assert.Contains("title=Solo Book\n", metadata, StringComparison.Ordinal);
    }

    [Fact]
    public void Aac_part_arguments_encode_aac_lc_to_mp4_without_part_tags()
    {
        var request = new PartEncodingRequest(
            @"C:\parts\000100.m4a.tmp",
            [@"C:\native\a.mp3", @"C:\native\b.mp3"],
            @"C:\work\tmp",
            48000,
            7,
            "000100",
            1)
        {
            Container = OutputPolicy.M4bContainer,
            Album = "Ignored Album",
            CoverImagePath = @"C:\work\cover.jpg",
        };

        List<string> arguments = BundledOpusPartEncoder.EncodeArguments(request, @"C:\work\tmp\graph.filtergraph");

        string[] expected =
        [
            "-hide_banner",
            "-nostdin",
            "-y",
            "-i",
            Path.GetFullPath(@"C:\native\a.mp3"),
            "-i",
            Path.GetFullPath(@"C:\native\b.mp3"),
            "-/filter_complex",
            Path.GetFullPath(@"C:\work\tmp\graph.filtergraph"),
            "-map",
            "[out]",
            "-c:a",
            "aac",
            "-b:a",
            "48000",
            "-ac",
            "1",
            "-movflags",
            "+faststart",
            "-f",
            "mp4",
            @"C:\parts\000100.m4a.tmp",
        ];
        Assert.Equal(expected, arguments);
    }

    [Fact]
    public void Remux_arguments_concat_parts_map_chapters_and_attach_cover()
    {
        var request = new M4bPackageRequest(
            @"C:\books\book--id\book.m4b",
            [@"C:\work\tmp\000100.m4a"],
            @"C:\work\tmp",
            new M4bBookMetadata("Book", "Author", "Book", [new M4bChapter("One", 0, 1000)]),
            @"C:\work\cover.jpg");

        List<string> arguments = BundledM4bPackager.RemuxArguments(
            request, @"C:\work\tmp\list.txt", @"C:\work\tmp\chapters.ffmeta", @"C:\books\book--id\book.m4b.tmp");

        string[] expected =
        [
            "-hide_banner",
            "-nostdin",
            "-y",
            "-f",
            "concat",
            "-safe",
            "0",
            "-i",
            @"C:\work\tmp\list.txt",
            "-i",
            @"C:\work\tmp\chapters.ffmeta",
            "-i",
            @"C:\work\cover.jpg",
            "-map",
            "0:a",
            "-map_metadata",
            "1",
            "-map_chapters",
            "1",
            "-map",
            "2:v",
            "-c:v",
            "mjpeg",
            "-disposition:v",
            "attached_pic",
            "-c:a",
            "copy",
            "-f",
            "ipod",
            "-movflags",
            "+faststart",
            @"C:\books\book--id\book.m4b.tmp",
        ];
        Assert.Equal(expected, arguments);
    }

    [Fact]
    public void Remux_arguments_keep_a_png_cover_as_png()
    {
        var request = new M4bPackageRequest(
            @"C:\books\book.m4b",
            [@"C:\work\tmp\000100.m4a"],
            @"C:\work\tmp",
            new M4bBookMetadata("Book", null, "Book", [new M4bChapter("One", 0, 1000)]),
            @"C:\work\cover.png");

        List<string> arguments = BundledM4bPackager.RemuxArguments(
            request, @"C:\work\tmp\list.txt", @"C:\work\tmp\chapters.ffmeta", @"C:\books\book.m4b.tmp");

        Assert.Equal("png", arguments[arguments.IndexOf("-c:v") + 1]);
    }

    [Fact]
    public async Task M4b_export_keeps_parts_in_the_work_tree_and_a_resume_reuses_them()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("m4b-export-resume");
        string workRoot = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workRoot);
        string booksParent = Path.Combine(caseDirectory, "books");
        ConversionSnapshot snapshot = M4bSnapshot();
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        Assert.Equal(["000100.m4a", "000101.m4a"], plan.Parts.Select(part => part.FileName).ToArray());

        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) => ScriptedOpusEncoder.WritePart(request, 1.0),
        };
        var recovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(workRoot).Recovery, snapshot.ConversionId, "snapshot-sha");
        using var cancellation = new CancellationTokenSource();
        var export = new ConversionExportRun(
            snapshot,
            plan,
            ConversionWorkTree.Open(workRoot),
            booksParent,
            encoder,
            concurrency: 1,
            recovery,
            cancellation,
            validationParallelism: 2);
        await export.RunAsync(new CommittedChunkFeed(
            CommittedChunks(snapshot), AsyncEnumerable.Empty<CommittedChunk>()));

        Assert.Null(export.Failure);
        Assert.Equal(2, export.CompletedParts);
        Assert.All(encoder.Requests, request =>
        {
            Assert.Equal(OutputPolicy.M4bContainer, request.Container);
            Assert.Contains(".m4a.", request.DestinationPath, StringComparison.Ordinal);
            Assert.StartsWith(
                Path.GetFullPath(ConversionWorkTree.Open(workRoot).Temp),
                Path.GetFullPath(request.DestinationPath),
                StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(
            ["000100.m4a", "000101.m4a"],
            recovery.Parts.Select(part => part.FileName).Order(StringComparer.Ordinal).ToArray());
        Assert.All(recovery.Parts, part => Assert.Equal(
            "tmp/" + part.FileName, part.RelativePath, StringComparer.Ordinal));
        Assert.False(Directory.Exists(export.BookDirectory)
            && Directory.GetFiles(export.BookDirectory, "*.m4a").Length > 0);

        var resumeEncoder = new ScriptedOpusEncoder();
        var resumeRecovery = new ConversionRecoveryLedger(
            ConversionWorkTree.Open(workRoot).Recovery,
            snapshot.ConversionId,
            "snapshot-sha",
            parts: [.. recovery.Parts]);
        using var resumeCancellation = new CancellationTokenSource();
        var resume = new ConversionExportRun(
            snapshot,
            plan,
            ConversionWorkTree.Open(workRoot),
            booksParent,
            resumeEncoder,
            concurrency: 1,
            resumeRecovery,
            resumeCancellation,
            validationParallelism: 2);
        await resume.RunAsync(new CommittedChunkFeed(
            CommittedChunks(snapshot), AsyncEnumerable.Empty<CommittedChunk>()));

        Assert.Null(resume.Failure);
        Assert.Equal(2, resume.CompletedParts);
        Assert.Empty(resumeEncoder.Requests);
    }

    [Fact]
    public void M4b_finalization_packages_one_m4b_and_writes_both_metadata_copies()
    {
        (ConversionSnapshot snapshot, PartPlan plan, ConversionWorkTree tree, string booksParent, ConversionRecoveryLedger recovery) =
            FinalizationSetup();
        var packager = new FakeM4bPackager();

        RecoveryFinalization finalization = ConversionFinalization.Run(
            snapshot, plan, booksParent, recovery, parallelism: 2, m4bPackager: packager, workTree: tree);

        Assert.True(finalization.FinalizeComplete);
        Assert.NotNull(packager.LastRequest);
        string folder = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        Assert.Equal(
            Path.Combine(booksParent, folder, "book.m4b"),
            packager.LastRequest.DestinationPath);
        Assert.Equal(
            plan.Parts.Select(part => Path.Combine(tree.Temp, part.FileName)).ToArray(),
            packager.LastRequest.PartPaths.ToArray());
        Assert.Equal("My Book", packager.LastRequest.Metadata.Title);
        Assert.Equal("Some Author", packager.LastRequest.Metadata.Artist);
        Assert.Equal("My Book", packager.LastRequest.Metadata.Album);
        Assert.Equal(
            [new M4bChapter("Chapter One", 0, 3750), new M4bChapter("Chapter Two", 3750, 4250)],
            packager.LastRequest.Metadata.Chapters.ToArray());
        Assert.True(File.Exists(packager.LastRequest.DestinationPath));

        string audioCopy = BookOutput.AudioMetadataPath(booksParent, folder);
        Assert.True(File.Exists(audioCopy));
        Assert.True(File.Exists(BookOutput.ParentMetadataPath(booksParent, folder)));
        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(audioCopy));
        JsonElement firstPart = metadata.RootElement.GetProperty("parts")[0];
        Assert.Equal("m4b_aac", firstPart.GetProperty("output_policy").GetProperty("container").GetString());
        Assert.Equal("aac", firstPart.GetProperty("audio").GetProperty("codec").GetString());
    }

    [Fact]
    public void M4b_finalization_without_a_packager_fails_at_the_finalize_stage()
    {
        (ConversionSnapshot snapshot, PartPlan plan, ConversionWorkTree tree, string booksParent, ConversionRecoveryLedger recovery) =
            FinalizationSetup();

        ConversionFailedException failure = Assert.Throws<ConversionFailedException>(
            () => ConversionFinalization.Run(snapshot, plan, booksParent, recovery, parallelism: 2));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Contains("packager", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(recovery.Finalization);
        _ = tree;
    }

    private static OutputPolicy M4bPolicy() => OutputPolicy.Create(
        48000, 7, 200, 600, container: OutputPolicy.M4bContainer);

    private static ConversionSnapshot M4bSnapshot() =>
        ChapterPartPlannerTests.Snapshot(
            [ChapterPartPlannerTests.Chapter(0)],
            ChapterPartPlannerTests.ChunksAcross(0, 2, 60_000),
            M4bPolicy());

    private static CommittedChunk[] CommittedChunks(ConversionSnapshot snapshot) =>
        snapshot.Chunks
            .Select(chunk => new CommittedChunk(chunk, $"native/{chunk.ChunkId}.mp3", $"sha-{chunk.Index}", 1.0))
            .ToArray();

    private static (ConversionSnapshot Snapshot, PartPlan Plan, ConversionWorkTree Tree, string BooksParent, ConversionRecoveryLedger Recovery) FinalizationSetup()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("m4b-finalize");
        string workRoot = Path.Combine(caseDirectory, "work");
        ConversionWorkTree tree = ConversionWorkTree.Open(workRoot);
        Directory.CreateDirectory(tree.Temp);
        string booksParent = Path.Combine(caseDirectory, "books");

        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot(
            [
                new SnapshotChapter(0, "Chapter One", true),
                new SnapshotChapter(1, "Chapter Two", true),
            ],
            [
                .. ChapterPartPlannerTests.ChunksAcross(0, 2, 60_000),
                ChapterPartPlannerTests.Chunk(2, 1, 100),
            ],
            M4bPolicy()) with
        {
            Book = new SnapshotBook(
                "book.epub", "book", "source-sha", BookTitle: "My Book", Author: "Some Author"),
        };
        PartPlan plan = ChapterPartPlanner.Plan(snapshot);
        double[] durations = [1.5, 2.25, 0.5];
        var parts = new List<RecoveryPart>();
        for (int index = 0; index < plan.Parts.Count; index++)
        {
            PlannedPart planned = plan.Parts[index];
            string path = Path.Combine(tree.Temp, planned.FileName);
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes("fake-aac-" + planned.FileName));
            string sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
            parts.Add(new RecoveryPart(
                planned.FileName,
                ConversionWorkTree.RelativeTempPath(planned.FileName),
                planned.ChapterOrdinal,
                planned.SpineIndex,
                planned.PartIndex,
                planned.PartCount,
                planned.TrackNumber,
                OpusExportPolicy.Identity(snapshot.OutputPolicy),
                [.. planned.Chunks.Select(chunk => new RecoveryPartInput(chunk.ChunkId, chunk.Index, chunk.TextSha256))],
                sha256,
                new RecoveryPartFormat("m4b_aac", "aac", 24000, 1, 48000, 7),
                durations[index]));
        }

        var recovery = new ConversionRecoveryLedger(tree.Recovery, snapshot.ConversionId, "snapshot-sha", parts: parts);
        return (snapshot, plan, tree, booksParent, recovery);
    }

    private sealed class FakeM4bPackager : IM4bPackager
    {
        public M4bPackageRequest? LastRequest { get; private set; }

        public M4bVerification Package(M4bPackageRequest request, CancellationToken cancellation)
        {
            LastRequest = request;
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, Encoding.UTF8.GetBytes("fake-m4b"));
            long totalMs = request.Metadata.Chapters.Count == 0 ? 0 : request.Metadata.Chapters[^1].EndMs;
            return new M4bVerification(totalMs / 1000.0, request.Metadata.Chapters.Count, "aac", 24000, 1);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// The real bundled pair end to end: AAC-LC parts through the Wave 3 filtergraph, one lossless
/// remux with chapters and cover art, and independent ffprobe proof of the finished book.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class M4bPackagerSlowTests
{
    [Fact]
    public void Bundled_tools_build_a_multi_chapter_m4b_with_cover_art()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("m4b-slow");
        string workDirectory = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workDirectory);
        string firstChunk = CreateChunk(caseDirectory, "chunk-000000.wav", 2.0);
        string secondChunk = CreateChunk(caseDirectory, "chunk-000001.wav", 1.0);
        string thirdChunk = CreateChunk(caseDirectory, "chunk-000002.wav", 1.5);
        string cover = CreateCover(caseDirectory);

        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        string firstPartPath = Path.Combine(workDirectory, "000100.m4a");
        EncodedPart firstPart = encoder.Encode(
            new PartEncodingRequest(firstPartPath, [firstChunk, secondChunk], workDirectory, 48000, 7, "000100", 1)
            {
                Container = OutputPolicy.M4bContainer,
            },
            CancellationToken.None);
        Assert.Equal("aac", firstPart.Codec);
        Assert.Equal(1, firstPart.Channels);
        Assert.Equal(24000, firstPart.SampleRateHz);
        Assert.InRange(firstPart.DurationSeconds, 2.9, 3.2);

        string secondPartPath = Path.Combine(workDirectory, "000200.m4a");
        EncodedPart secondPart = encoder.Encode(
            new PartEncodingRequest(secondPartPath, [thirdChunk], workDirectory, 48000, 7, "000200", 2)
            {
                Container = OutputPolicy.M4bContainer,
            },
            CancellationToken.None);
        Assert.InRange(secondPart.DurationSeconds, 1.4, 1.7);

        var metadata = new M4bBookMetadata(
            "Slow Book",
            "Slow Author",
            "Slow Book",
            M4bFfMetadata.BuildChapters(
            [
                new M4bChapterInput("Chapter One", [firstPart.DurationSeconds]),
                new M4bChapterInput("Chapter Two", [secondPart.DurationSeconds]),
            ]));
        string destination = Path.Combine(caseDirectory, "books", "slow-book.m4b");
        var request = new M4bPackageRequest(
            destination, [firstPartPath, secondPartPath], workDirectory, metadata, cover);
        using var packager = new BundledM4bPackager(FfmpegFixture.Tools);
        M4bVerification verification = packager.Package(request, CancellationToken.None);

        double expectedSeconds = firstPart.DurationSeconds + secondPart.DurationSeconds;
        Assert.Equal(2, verification.ChapterCount);
        Assert.Equal("aac", verification.Codec);
        Assert.Equal(1, verification.Channels);
        Assert.InRange(verification.DurationSeconds, expectedSeconds - 0.5, expectedSeconds + 0.5);
        Assert.True(File.Exists(destination));

        JsonElement root = ProbeBook(destination);
        JsonElement[] chapters = root.GetProperty("chapters").EnumerateArray().ToArray();
        Assert.Equal(2, chapters.Length);
        Assert.Equal(
            ["Chapter One", "Chapter Two"],
            chapters.Select(chapter => chapter.GetProperty("tags").GetProperty("title").GetString()!).ToArray());
        Assert.All(chapters, chapter => Assert.Equal(
            "1/1000", chapter.GetProperty("time_base").GetString()));
        long firstStart = chapters[0].GetProperty("start").GetInt64();
        long firstEnd = chapters[0].GetProperty("end").GetInt64();
        long secondStart = chapters[1].GetProperty("start").GetInt64();
        long secondEnd = chapters[1].GetProperty("end").GetInt64();
        Assert.Equal(0, firstStart);
        Assert.Equal(firstEnd, secondStart);
        Assert.True(secondEnd > secondStart);
        Assert.InRange(secondEnd, (long)((expectedSeconds - 0.1) * 1000), (long)((expectedSeconds + 0.1) * 1000));

        JsonElement[] streams = root.GetProperty("streams").EnumerateArray().ToArray();
        Assert.Contains(streams, stream =>
            stream.GetProperty("codec_name").GetString() == "aac"
            && stream.GetProperty("channels").GetInt32() == 1);
        Assert.Contains(streams, stream =>
            stream.TryGetProperty("disposition", out JsonElement disposition)
            && disposition.TryGetProperty("attached_pic", out JsonElement attached)
            && attached.GetInt32() == 1);
        JsonElement tags = root.GetProperty("format").GetProperty("tags");
        Assert.Equal("Slow Book", tags.GetProperty("title").GetString());
        Assert.Equal("Slow Author", tags.GetProperty("artist").GetString());
        Assert.Equal("Slow Book", tags.GetProperty("album").GetString());
    }

    [Fact]
    public void An_aac_part_with_the_audio_chain_encodes_at_24_khz()
    {
        // loudnorm resamples its output to 96 kHz; the part graph promises 24 kHz and AAC keeps
        // whatever rate the graph hands it, so the chain must end back at 24 kHz.
        string caseDirectory = WorkPaths.NewCaseDirectory("m4b-aac-chain");
        string workDirectory = Path.Combine(caseDirectory, "work");
        Directory.CreateDirectory(workDirectory);
        string chunk = CreateChunk(caseDirectory, "chunk-000000.wav", 2.0);
        OutputPolicy policy = OutputPolicy.Create(48000, 7, container: OutputPolicy.M4bContainer);
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);

        EncodedPart part = encoder.Encode(
            new PartEncodingRequest(
                Path.Combine(workDirectory, "000200.m4a"), [chunk], workDirectory, 48000, 7, "000200", 2)
            {
                Container = OutputPolicy.M4bContainer,
                ChainFilter = AudioChainFilter.Build(policy),
                TwoPassLoudnorm = true,
                LoudnormPreChainFilter = AudioChainFilter.BuildBeforeNormalize(policy),
                LoudnormPostChainFilter = AudioChainFilter.BuildAfterNormalize(policy),
                TargetLoudnessLufs = policy.TargetLoudnessLufs,
                TrimChunkEdges = policy.SilenceRemovalEnabled,
            },
            CancellationToken.None);

        Assert.Equal("aac", part.Codec);
        Assert.Equal(24000, part.SampleRateHz);
        Assert.Equal(1, part.Channels);
    }

    private static string CreateChunk(string directory, string name, double seconds)
    {
        string destination = Path.Combine(directory, name);
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            [
                "-hide_banner",
                "-nostdin",
                "-v",
                "error",
                "-y",
                "-f",
                "lavfi",
                "-i",
                "sine=frequency=440:sample_rate=24000:duration="
                + seconds.ToString("0.###", CultureInfo.InvariantCulture),
                "-c:a",
                "pcm_s16le",
                "-ac",
                "1",
                destination,
            ],
            directory,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return destination;
    }

    private static string CreateCover(string directory)
    {
        string destination = Path.Combine(directory, "cover.jpg");
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            [
                "-hide_banner",
                "-nostdin",
                "-v",
                "error",
                "-y",
                "-f",
                "lavfi",
                "-i",
                "color=c=red:s=64x64:d=0.04:r=1",
                "-frames:v",
                "1",
                destination,
            ],
            directory,
            TimeSpan.FromMinutes(2),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return destination;
    }

    private static JsonElement ProbeBook(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            [
                "-hide_banner",
                "-v",
                "error",
                "-show_chapters",
                "-show_entries",
                "stream=codec_name,channels,sample_rate:stream_disposition:format=duration:format_tags",
                "-of",
                "json",
                path,
            ],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
        return document.RootElement.Clone();
    }
}
