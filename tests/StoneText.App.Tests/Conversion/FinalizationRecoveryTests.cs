using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Finalization over real directories and real metadata files: a metadata copy that cannot be
/// written leaves the other copy committed, the record honest, and Resume writing only the
/// missing copy; an existing file with different bytes is never overwritten; the copy beside the
/// audio and the copy above the book folder stay independent.
/// </summary>
public sealed class FinalizationRecoveryTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_blocked_parent_copy_keeps_the_audio_copy_and_resume_writes_only_the_parent()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-parent-blocked");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        Directory.CreateDirectory(ParentCopy(ready));

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ConversionStatus.Phase);
        Assert.True(File.Exists(AudioCopy(ready)));
        Assert.True(Directory.Exists(ParentCopy(ready)));
        JsonNode finalization = FinalizationOf(ready);
        Assert.True(finalization["audio_copy_committed"]!.GetValue<bool>());
        Assert.False(finalization["parent_copy_committed"]!.GetValue<bool>());
        Assert.False(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.True(finalization["cleanup_pending"]!.GetValue<bool>());
        Assert.Null(RecoveryNode(ready)["failure"]);
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
        Assert.Equal(8, Directory.GetFiles(Path.Combine(ready.WorkRoot, "native"), "*.mp3").Length);

        byte[] innerBytes = File.ReadAllBytes(AudioCopy(ready));
        Dictionary<string, (string Hash, DateTime Written)> partsBefore = PartState(ready);
        Directory.Delete(ParentCopy(ready));

        var encoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Finalized, reopened.ConversionStatus.Phase);
        Assert.Empty(encoder.Requests);
        Assert.Equal(innerBytes, File.ReadAllBytes(AudioCopy(ready)));
        Assert.True(File.Exists(ParentCopy(ready)));
        Assert.Equal(innerBytes, File.ReadAllBytes(ParentCopy(ready)));
        Assert.True(FinalizationOf(ready)["finalize_complete"]!.GetValue<bool>());
        AssertPartsUnchanged(partsBefore, ready);
    }

    [Fact]
    public async Task A_blocked_audio_copy_keeps_the_parent_copy_and_resume_writes_only_the_audio()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-audio-blocked");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        Directory.CreateDirectory(Path.Combine(BooksParent(ready), Folder));
        Directory.CreateDirectory(AudioCopy(ready));

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Equal(ConversionPhase.Failed, ready.Workflow.ConversionStatus.Phase);
        Assert.True(Directory.Exists(AudioCopy(ready)));
        Assert.True(File.Exists(ParentCopy(ready)));
        JsonNode finalization = FinalizationOf(ready);
        Assert.False(finalization["audio_copy_committed"]!.GetValue<bool>());
        Assert.True(finalization["parent_copy_committed"]!.GetValue<bool>());
        Assert.False(finalization["finalize_complete"]!.GetValue<bool>());
        Assert.True(finalization["cleanup_pending"]!.GetValue<bool>());
        Assert.Null(RecoveryNode(ready)["failure"]);

        byte[] parentBytes = File.ReadAllBytes(ParentCopy(ready));
        Dictionary<string, (string Hash, DateTime Written)> partsBefore = PartState(ready);
        Directory.Delete(AudioCopy(ready));

        var encoder = new ScriptedOpusEncoder();
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted(), encoder: encoder);
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Finalized, reopened.ConversionStatus.Phase);
        Assert.Empty(encoder.Requests);
        Assert.Equal(parentBytes, File.ReadAllBytes(ParentCopy(ready)));
        Assert.True(File.Exists(AudioCopy(ready)));
        Assert.Equal(parentBytes, File.ReadAllBytes(AudioCopy(ready)));
        Assert.True(FinalizationOf(ready)["finalize_complete"]!.GetValue<bool>());
        AssertPartsUnchanged(partsBefore, ready);
    }

    [Fact]
    public async Task Existing_parent_metadata_with_different_bytes_is_never_overwritten()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-parent-foreign");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        Directory.CreateDirectory(BooksParent(ready));
        byte[] foreign = Encoding.UTF8.GetBytes("{\"foreign\":true}");
        File.WriteAllBytes(ParentCopy(ready), foreign);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Contains("above the book folder", failure.Reason, StringComparison.Ordinal);
        Assert.Contains(ParentCopy(ready), failure.Reason, StringComparison.Ordinal);
        Assert.Contains("never overwritten", failure.Reason, StringComparison.Ordinal);
        Assert.Equal(foreign, File.ReadAllBytes(ParentCopy(ready)));
        JsonNode finalization = FinalizationOf(ready);
        Assert.False(finalization["parent_copy_committed"]!.GetValue<bool>());
        Assert.False(finalization["finalize_complete"]!.GetValue<bool>());

        File.Delete(ParentCopy(ready));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, Scripted());
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Finalized, reopened.ConversionStatus.Phase);
        byte[] committed = File.ReadAllBytes(AudioCopy(ready));
        Assert.Equal(committed, File.ReadAllBytes(ParentCopy(ready)));
        using JsonDocument inner = JsonDocument.Parse(committed);
        using JsonDocument parent = JsonDocument.Parse(File.ReadAllBytes(ParentCopy(ready)));
        Assert.Equal(ReadyWorkflow.ConversionId, inner.RootElement.GetProperty("conversion_id").GetString());
        Assert.Equal(ReadyWorkflow.ConversionId, parent.RootElement.GetProperty("conversion_id").GetString());
    }

    [Fact]
    public async Task The_parent_copy_survives_deleting_the_audio_folder_and_same_stem_books_stay_distinct()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-parent-survives");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);
        Assert.Equal(ConversionPhase.Finalized, ready.Workflow.ConversionStatus.Phase);

        byte[] parentBytes = File.ReadAllBytes(ParentCopy(ready));
        Directory.Delete(Path.Combine(BooksParent(ready), Folder), recursive: true);
        Assert.False(Directory.Exists(Path.Combine(BooksParent(ready), Folder)));
        Assert.Equal(parentBytes, File.ReadAllBytes(ParentCopy(ready)));

        using (JsonDocument metadata = JsonDocument.Parse(parentBytes))
        {
            JsonElement root = metadata.RootElement;
            Assert.Equal(ExportedBookMetadata.CurrentSchemaVersion, root.GetProperty("schema_version").GetInt32());
            Assert.Equal(ReadyWorkflow.ConversionId, root.GetProperty("conversion_id").GetString());
            Assert.NotEmpty(root.GetProperty("parts").EnumerateArray());
        }

        string otherId = "99999999-9999-4999-8999-999999999999";
        string otherParent = Path.Combine(BooksParent(ready), $"ready--{otherId}.json");
        Assert.NotEqual(ParentCopy(ready), otherParent);
        byte[] foreign = Encoding.UTF8.GetBytes("{\"foreign\":true}");
        File.WriteAllBytes(otherParent, foreign);
        Assert.Equal(foreign, File.ReadAllBytes(otherParent));
        Assert.Equal(parentBytes, File.ReadAllBytes(ParentCopy(ready)));
    }

    [Fact]
    public async Task A_missing_voice_blocks_only_new_synthesis_and_committed_audio_finalizes_offline()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("finalize-offline");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 8);
        Assert.Equal(ConversionPhase.Cancelled, ready.Workflow.ConversionStatus.Phase);
        Assert.Equal(8, ready.Workflow.ConversionStatus.CompletedChunks);
        var provider = new ScriptedProvider(
            ConversionTestSupport.CatalogFor(ReadyBook.UnknownVoice, ReadyBook.TomVoice),
            (request, _, _) => throw new InvalidOperationException(
                "A resume with every chunk committed must not synthesize."));

        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Finalized, reopened.ConversionStatus.Phase);
        Assert.Empty(provider.Requests);
        byte[] metadata = File.ReadAllBytes(AudioCopy(ready));
        Assert.Equal(metadata, File.ReadAllBytes(ParentCopy(ready)));
        Assert.Equal(8, Directory.GetFiles(Path.Combine(ready.WorkRoot, "native"), "*.mp3").Length);
    }

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static string Folder => BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);

    private static string BooksParent(ReadyWorkflow ready) => Path.Combine(ready.DataRoot, "books");

    private static string AudioCopy(ReadyWorkflow ready) =>
        Path.Combine(BooksParent(ready), Folder, $"{Folder}.json");

    private static string ParentCopy(ReadyWorkflow ready) =>
        Path.Combine(BooksParent(ready), $"{Folder}.json");

    private static JsonNode RecoveryNode(ReadyWorkflow ready) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(ready.WorkRoot, "recovery.json")))!;

    private static JsonNode FinalizationOf(ReadyWorkflow ready) => RecoveryNode(ready)["finalization"]!;

    private static Dictionary<string, (string Hash, DateTime Written)> PartState(ReadyWorkflow ready)
    {
        string folder = Path.Combine(BooksParent(ready), Folder);
        return Directory.GetFiles(folder, "*.opus")
            .Order(StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetFileName(path)!,
                path => (ConversionTestSupport.Sha256OfFile(path), File.GetLastWriteTimeUtc(path)));
    }

    private static void AssertPartsUnchanged(
        Dictionary<string, (string Hash, DateTime Written)> before, ReadyWorkflow ready)
    {
        string folder = Path.Combine(BooksParent(ready), Folder);
        foreach ((string name, (string hash, DateTime written)) in before)
        {
            string path = Path.Combine(folder, name);
            Assert.Equal(hash, ConversionTestSupport.Sha256OfFile(path));
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        }
    }
}
