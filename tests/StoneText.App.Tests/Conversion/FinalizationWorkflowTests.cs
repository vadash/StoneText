using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The finalization seam over real work trees: an interrupted export resumes offline, writes both
/// metadata copies byte-identically, and reports finalized; a finalized conversion resumes without
/// touching any committed output. The metadata record is asserted as exported provenance, never as
/// a pointer back into the work tree.
/// </summary>
public sealed class FinalizationWorkflowTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task An_interrupted_export_resumes_offline_and_finalizes_both_metadata_copies()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-resume");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, cancellation) =>
            {
                entered.TrySetResult();
                release.Task.Wait(Wait);
                cancellation.ThrowIfCancellationRequested();
                return ScriptedOpusEncoder.WritePart(request, 0.25);
            },
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: encoder);
        var allChunks = new CollectingProgress(report =>
            report.Stage == "synthesizing" && report.TotalChunks > 0
            && report.CompletedChunks == report.TotalChunks);

        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None, allChunks);
        await Task.WhenAll(allChunks.Signalled, entered.Task).WaitAsync(Wait);
        ready.Workflow.CancelConversion();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait));

        Assert.Equal(ConversionPhase.Cancelled, ready.Workflow.ConversionStatus.Phase);
        Assert.Empty(PartFiles(ready));
        string[] nativeBefore = NativeAudioHashes(ready);
        Assert.Equal(8, nativeBefore.Length);

        var provider = new FailingProvider();
        var resumeEncoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider, encoder: resumeEncoder);
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Finalized, reopened.ConversionStatus.Phase);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(2, resumeEncoder.Requests.Count);
        Assert.Equal(nativeBefore, NativeAudioHashes(ready));

        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string audioCopy = Path.Combine(ready.DataRoot, "books", folder, $"{folder}.json");
        string parentCopy = Path.Combine(ready.DataRoot, "books", $"{folder}.json");
        Assert.True(File.Exists(audioCopy));
        Assert.True(File.Exists(parentCopy));
        byte[] metadataBytes = File.ReadAllBytes(audioCopy);
        Assert.Equal(metadataBytes, File.ReadAllBytes(parentCopy));

        JsonNode recovery = ReadNode(Path.Combine(ready.WorkRoot, "recovery.json"));
        Assert.Equal("finalize", recovery["phase"]!.GetValue<string>());
        Assert.Null(recovery["failure"]);
        JsonNode finalization = recovery["finalization"]!;
        Assert.True(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.True(finalization["cleanup_pending"]!.GetValue<bool>());
        Assert.True(finalization["audio_copy_committed"]!.GetValue<bool>());
        Assert.True(finalization["parent_copy_committed"]!.GetValue<bool>());
        Assert.Equal($"books/{folder}/{folder}.json", finalization["audio_metadata_path"]!.GetValue<string>());
        Assert.Equal($"books/{folder}.json", finalization["parent_metadata_path"]!.GetValue<string>());
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(metadataBytes)),
            finalization["content_sha256"]!.GetValue<string>());

        string metadataText = System.Text.Encoding.UTF8.GetString(metadataBytes);
        Assert.DoesNotContain(ready.DataRoot, metadataText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ready.WorkRoot, metadataText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("native/", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain(".mp3", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain(".tmp", metadataText, StringComparison.Ordinal);

        using JsonDocument metadata = JsonDocument.Parse(metadataBytes);
        JsonElement root = metadata.RootElement;
        JsonNode snapshot = ReadNode(Path.Combine(ready.WorkRoot, "snapshot.json"));
        Assert.Equal(ExportedBookMetadata.CurrentSchemaVersion, root.GetProperty("schema_version").GetInt32());
        Assert.Equal(ReadyWorkflow.ConversionId, root.GetProperty("conversion_id").GetString());

        JsonElement source = root.GetProperty("source");
        Assert.Equal("ready.epub", source.GetProperty("file_name").GetString());
        Assert.Equal("ready", source.GetProperty("book_stem").GetString());
        Assert.Equal(
            snapshot["book"]!["source_sha256"]!.GetValue<string>(),
            source.GetProperty("source_sha256").GetString());

        JsonElement[] chapters = root.GetProperty("chapters").EnumerateArray().ToArray();
        Assert.Equal([0, 1], chapters.Select(chapter => chapter.GetProperty("spine_index").GetInt32()).ToArray());
        Assert.Equal(
            ["Text/ch01.xhtml", "Text/ch02.xhtml"],
            chapters.Select(chapter => chapter.GetProperty("source_href").GetString()!).ToArray());
        Assert.All(chapters, chapter => Assert.True(chapter.GetProperty("included").GetBoolean()));

        JsonElement character = Assert.Single(root.GetProperty("characters").EnumerateArray().ToArray());
        Assert.Equal("1", character.GetProperty("character_id").GetString());
        Assert.Equal("Tom", character.GetProperty("display_name").GetString());
        Assert.Empty(character.GetProperty("aliases").EnumerateArray());
        Assert.Equal(
            ["1"],
            character.GetProperty("original_ids").EnumerateArray().Select(id => id.GetString()!).ToArray());
        Assert.Equal(1, character.GetProperty("passage_count").GetInt32());

        JsonElement[] assignments = root.GetProperty("assignments").EnumerateArray().ToArray();
        Assert.Equal(3, assignments.Length);
        Assert.All(assignments, assignment =>
        {
            Assert.Equal(EdgeProvider.ProviderId, assignment.GetProperty("provider").GetString());
            Assert.Equal("manual", assignment.GetProperty("provenance").GetString());
        });
        JsonElement narrator = assignments.Single(
            assignment => assignment.GetProperty("role").GetString() == "narrator");
        Assert.Equal(ReadyBook.NarratorVoice, narrator.GetProperty("voice_id").GetString());

        JsonElement casting = root.GetProperty("casting");
        Assert.True(casting.GetProperty("us").GetBoolean());
        Assert.True(casting.GetProperty("uk").GetBoolean());
        Assert.False(casting.GetProperty("other").GetBoolean());

        RecoveryPart[] recorded = RecoveryParts(ready);
        JsonElement[] exported = root.GetProperty("parts").EnumerateArray().ToArray();
        Assert.Equal(recorded.Select(part => part.FileName), exported.Select(part => part.GetProperty("file_name").GetString()));
        for (int index = 0; index < exported.Length; index++)
        {
            JsonElement part = exported[index];
            Assert.Equal(recorded[index].TrackNumber, part.GetProperty("track_number").GetInt32());
            Assert.Equal(recorded[index].PartIndex, part.GetProperty("part_index").GetInt32());
            Assert.Equal(recorded[index].PartCount, part.GetProperty("part_count").GetInt32());
            Assert.Equal(recorded[index].ChapterOrdinal, part.GetProperty("chapter_ordinal").GetInt32());
            Assert.Equal(
                recorded[index].Inputs.Select(input => input.ChunkId),
                part.GetProperty("chunk_ids").EnumerateArray().Select(chunk => chunk.GetString()));
            Assert.True(part.GetProperty("duration_seconds").GetDouble() > 0);

            JsonElement audio = part.GetProperty("audio");
            Assert.Equal("ogg_opus", audio.GetProperty("container").GetString());
            Assert.Equal("opus", audio.GetProperty("codec").GetString());
            Assert.Equal(48000, audio.GetProperty("sample_rate_hz").GetInt32());
            Assert.Equal(1, audio.GetProperty("channels").GetInt32());
            Assert.Equal(48000, audio.GetProperty("nominal_bitrate_bps").GetInt32());

            JsonElement policy = part.GetProperty("output_policy");
            Assert.Equal("ogg_opus", policy.GetProperty("container").GetString());
            Assert.Equal("vbr", policy.GetProperty("rate_control").GetString());
            Assert.Equal("mono", policy.GetProperty("channels").GetString());
            Assert.Equal(48000, policy.GetProperty("nominal_bitrate_bps").GetInt32());
            Assert.Equal(7, policy.GetProperty("compression_level").GetInt32());
            Assert.Equal("numeric", policy.GetProperty("naming_scheme").GetString());
            Assert.Equal(6, policy.GetProperty("naming_width").GetInt32());
            Assert.Equal(100, policy.GetProperty("chapter_step").GetInt32());
        }
    }

    [Fact]
    public async Task Resuming_a_finalized_conversion_changes_no_committed_output()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-idempotent");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);
        Assert.Equal(ConversionPhase.Finalized, ready.Workflow.ConversionStatus.Phase);

        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string audioCopy = Path.Combine(ready.DataRoot, "books", folder, $"{folder}.json");
        string parentCopy = Path.Combine(ready.DataRoot, "books", $"{folder}.json");
        byte[] audioMetadata = File.ReadAllBytes(audioCopy);
        byte[] parentMetadata = File.ReadAllBytes(parentCopy);
        var audioParts = Directory.GetFiles(Path.Combine(ready.DataRoot, "books", folder), "*.opus")
            .Order(StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetFileName(path)!,
                path => (Hash: Sha256(path), Written: File.GetLastWriteTimeUtc(path)));
        Assert.Equal(2, audioParts.Count);

        var encoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Finalized, reopened.ConversionStatus.Phase);
        Assert.Empty(encoder.Requests);
        Assert.Equal(audioMetadata, File.ReadAllBytes(audioCopy));
        Assert.Equal(parentMetadata, File.ReadAllBytes(parentCopy));
        foreach ((string name, (string hash, DateTime written)) in audioParts)
        {
            string path = Path.Combine(ready.DataRoot, "books", folder, name);
            Assert.Equal(hash, Sha256(path));
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        }
        Assert.True(reopened.UnfinishedConversion!.Finalized);
    }

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static string[] PartFiles(ReadyWorkflow ready)
    {
        string folder = Path.Combine(
            ready.DataRoot, "books", BookOutput.FolderName("ready", ReadyWorkflow.ConversionId));
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.opus").Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal).ToArray()
            : [];
    }

    private static string[] NativeAudioHashes(ReadyWorkflow ready) =>
        Directory.GetFiles(Path.Combine(ready.WorkRoot, "native"), "*.mp3")
            .Order(StringComparer.Ordinal)
            .Select(Sha256)
            .ToArray();

    private static string Sha256(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static JsonNode ReadNode(string path) => JsonNode.Parse(File.ReadAllText(path))!;

    private static RecoveryPart[] RecoveryParts(ReadyWorkflow ready)
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(ready.WorkRoot, "recovery.json")));
        return document.RootElement.GetProperty("parts").Deserialize<RecoveryPart[]>(ConversionJson.Options) ?? [];
    }

    /// <summary>A provider a fully committed resume must never reach.</summary>
    private sealed class FailingProvider : IEdgeSpeechProvider
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public EdgeCatalogResult Catalog(CancellationToken cancellation)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("A resume with every chunk committed must not read the catalog.");
        }

        public EdgeSynthesisResult Synthesize(
            EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("A resume with every chunk committed must not synthesize.");
        }
    }
}
