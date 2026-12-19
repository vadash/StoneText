using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Pronunciation lexicon integration at the workflow seam: the frozen synthesis identity records
/// the lexicon hash, synthesis applies the replacements, an edited lexicon stops a resume as a
/// mismatch, and a pre-existing snapshot without the additive field resumes when no lexicon is
/// active.
/// </summary>
public sealed class LexiconConversionTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private const string LexiconJson =
        """
        [
          { "pattern": "Hello there", "replacement": "Hullo thar" }
        ]
        """;

    private static void WriteLexicon(string dataRoot, string json) =>
        File.WriteAllText(PronunciationLexicon.GlobalPath(dataRoot), json);

    [Fact]
    public async Task Synthesis_applies_the_active_lexicon_and_freezes_its_hash()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lexicon");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        WriteLexicon(ready.DataRoot, LexiconJson);
        string expectedHash = PronunciationLexicon.Load(ready.DataRoot).ContentSha256;

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await ready.Workflow.StartConversionAsync(CancellationToken.None, retained.AtFinalized).WaitAsync(Wait);

        Assert.Contains(provider.Requests, request => request.Text == "Hullo thar.");
        Assert.DoesNotContain(provider.Requests, request => request.Text == "Hello there.");
        using JsonDocument snapshot = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(retained.CopyRoot).Snapshot));
        JsonElement synthesis = snapshot.RootElement.GetProperty("synthesis");
        Assert.Equal(expectedHash, synthesis.GetProperty("pronunciation_lexicon_sha256").GetString());
    }

    [Fact]
    public async Task An_edited_lexicon_stops_a_resume_as_a_mismatch_before_any_request()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lexicon-mismatch");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        WriteLexicon(ready.DataRoot, LexiconJson);
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));

        Assert.True(failure.IsMismatch);
        Assert.Contains("pronunciation_lexicon_sha256", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task A_snapshot_without_the_lexicon_hash_resumes_when_no_lexicon_is_active()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lexicon-absent");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        JsonNode snapshot = ConversionTestSupport.ReadNode(ready.Tree.Snapshot);
        JsonNode synthesis = snapshot["synthesis"]!;
        Assert.True(synthesis.AsObject().Remove("pronunciation_lexicon_sha256"));
        ConversionTestSupport.WriteJson(ready.Tree.Snapshot, snapshot);
        JsonNode recovery = ConversionTestSupport.ReadNode(ready.Tree.Recovery);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(ready.Tree.Snapshot));
        ConversionTestSupport.WriteJson(ready.Tree.Recovery, recovery);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);

        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
    }
}
