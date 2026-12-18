using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The one recovery.json writer: chunk commits are held in memory and flushed by the next part,
/// phase, failure, finalization, or explicit write, so a run does not rewrite the whole document
/// on every chunk while a flush still carries every pending entry.
/// </summary>
public sealed class ConversionRecoveryLedgerTests
{
    private const string ConversionId = "17171717-1717-4717-8717-171717171717";

    private const string SnapshotSha256 =
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public void A_chunk_commit_is_deferred_until_an_explicit_write()
    {
        string directory = WorkPaths.NewCaseDirectory("ledger-deferred");
        string path = Path.Combine(directory, "recovery.json");
        ConversionRecoveryLedger.WriteInitial(path, ConversionId, SnapshotSha256);
        byte[] initial = File.ReadAllBytes(path);
        var ledger = new ConversionRecoveryLedger(path, ConversionId, SnapshotSha256);

        ledger.CommitChunk(Chunk(0));

        Assert.Equal(initial, File.ReadAllBytes(path));
        ledger.Write();
        using JsonDocument written = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement chunk = Assert.Single(written.RootElement.GetProperty("chunks").EnumerateArray());
        Assert.Equal("chunk-000000", chunk.GetProperty("chunk_id").GetString());
    }

    [Fact]
    public void BeginExport_flushes_pending_chunks_and_advances_the_phase()
    {
        string directory = WorkPaths.NewCaseDirectory("ledger-begin-export");
        string path = Path.Combine(directory, "recovery.json");
        ConversionRecoveryLedger.WriteInitial(path, ConversionId, SnapshotSha256);
        byte[] initial = File.ReadAllBytes(path);
        var ledger = new ConversionRecoveryLedger(path, ConversionId, SnapshotSha256);
        ledger.CommitChunk(Chunk(0));

        ledger.BeginExport();

        Assert.NotEqual(initial, File.ReadAllBytes(path));
        using JsonDocument written = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(ConversionRecoveryLedger.ExportPhase, written.RootElement.GetProperty("phase").GetString());
        Assert.Single(written.RootElement.GetProperty("chunks").EnumerateArray());
    }

    [Fact]
    public void WriteFailureBestEffort_flushes_pending_chunks()
    {
        string directory = WorkPaths.NewCaseDirectory("ledger-failure");
        string path = Path.Combine(directory, "recovery.json");
        ConversionRecoveryLedger.WriteInitial(path, ConversionId, SnapshotSha256);
        var ledger = new ConversionRecoveryLedger(path, ConversionId, SnapshotSha256);
        ledger.CommitChunk(Chunk(0));

        ledger.WriteFailureBestEffort(new RecoveryFailure(
            ConversionStage.Synthesis, "chunk-000000", 0, "narrator", "The request failed."));

        using JsonDocument written = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Single(written.RootElement.GetProperty("chunks").EnumerateArray());
        Assert.Equal(
            "The request failed.",
            written.RootElement.GetProperty("failure").GetProperty("reason").GetString());
    }

    [Fact]
    public void CommitPart_flushes_pending_chunks_with_the_new_part()
    {
        string directory = WorkPaths.NewCaseDirectory("ledger-commit-part");
        string path = Path.Combine(directory, "recovery.json");
        ConversionRecoveryLedger.WriteInitial(path, ConversionId, SnapshotSha256);
        var ledger = new ConversionRecoveryLedger(path, ConversionId, SnapshotSha256);
        ledger.CommitChunk(Chunk(0));

        ledger.CommitPart(Part("000100.opus"));

        using JsonDocument written = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Single(written.RootElement.GetProperty("chunks").EnumerateArray());
        JsonElement part = Assert.Single(written.RootElement.GetProperty("parts").EnumerateArray());
        Assert.Equal("000100.opus", part.GetProperty("file_name").GetString());
    }

    [Fact]
    public void RemovePart_flushes_pending_chunks()
    {
        string directory = WorkPaths.NewCaseDirectory("ledger-remove-part");
        string path = Path.Combine(directory, "recovery.json");
        ConversionRecoveryLedger.WriteInitial(path, ConversionId, SnapshotSha256);
        var ledger = new ConversionRecoveryLedger(
            path, ConversionId, SnapshotSha256, parts: [Part("000100.opus")]);
        ledger.CommitChunk(Chunk(0));

        ledger.RemovePart("000100.opus");

        using JsonDocument written = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Single(written.RootElement.GetProperty("chunks").EnumerateArray());
        Assert.Empty(written.RootElement.GetProperty("parts").EnumerateArray());
    }

    [Fact]
    public void RecordFinalization_flushes_pending_chunks_with_the_finalization_state()
    {
        string directory = WorkPaths.NewCaseDirectory("ledger-finalization");
        string path = Path.Combine(directory, "recovery.json");
        ConversionRecoveryLedger.WriteInitial(path, ConversionId, SnapshotSha256);
        var ledger = new ConversionRecoveryLedger(path, ConversionId, SnapshotSha256);
        ledger.CommitChunk(Chunk(0));

        ledger.RecordFinalization(new RecoveryFinalization(
            "books/ready--conversion/audio.json",
            "books/ready--conversion.json",
            new string('b', 64),
            AudioCopyCommitted: true,
            ParentCopyCommitted: true,
            FinalizeComplete: true,
            CleanupPending: true));

        using JsonDocument written = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Single(written.RootElement.GetProperty("chunks").EnumerateArray());
        Assert.Equal(
            ConversionRecoveryLedger.FinalizePhase,
            written.RootElement.GetProperty("phase").GetString());
        Assert.True(
            written.RootElement.GetProperty("finalization").GetProperty("finalize_complete").GetBoolean());
    }

    private static RecoveryChunk Chunk(int index) => new(
        $"chunk-{index:D6}",
        index,
        new string('a', 64),
        "edge",
        "voice-narrator",
        "mp3/24000hz/mono/96000bps",
        "sha256:runtime",
        $"native/chunk-{index:D6}.mp3",
        new string('c', 64),
        new RecoveryFormat("mp3", 24000, 1, 96000),
        1.0);

    private static RecoveryPart Part(string fileName) => new(
        fileName,
        $"books/ready--{ConversionId}/{fileName}",
        0,
        0,
        0,
        1,
        1,
        "policy",
        [new RecoveryPartInput("chunk-000000", 0, new string('c', 64))],
        new string('d', 64),
        new RecoveryPartFormat("ogg_opus", "opus", 48000, 1, 48000, 7),
        1.0);
}
