using System.Text.Json.Nodes;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Resuming a conversion whose snapshot records the cast round, or whose snapshot predates the
/// field: the frozen round comes back as written, and an older snapshot resumes as round 0 with
/// the same assignments, without a recast and without a schema migration.
/// </summary>
public sealed partial class ConversionResumeTests
{
    [Fact]
    public async Task A_snapshot_that_records_a_cast_round_resumes_with_that_round()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-cast-round");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string snapshotPath = ready.Tree.Snapshot;
        string recoveryPath = ready.Tree.Recovery;
        string[] frozenNames = ready.Workflow.ReadSnapshot().Cast.Roles
            .Select(role => role.DisplayName).ToArray();
        string[] frozenVoices = ready.Workflow.ReadSnapshot().Cast.Roles
            .Select(role => ready.Workflow.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Voice.VoiceId)
            .ToArray();

        JsonNode snapshot = ConversionTestSupport.ReadNode(snapshotPath);
        Assert.Equal(0, snapshot["cast_round"]!.GetValue<int>());
        snapshot["cast_round"] = 3;
        ConversionTestSupport.WriteJson(snapshotPath, snapshot);
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(snapshotPath));
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        Assert.NotNull(reopened.ReadSnapshot().Unfinished);

        int? restoredRound = null;
        string[]? restoredNames = null;
        string[]? restoredVoices = null;
        var capture = new InlineProgress(report =>
        {
            if (report.Stage != "synthesizing" || restoredRound is not null)
                return;
            restoredRound = reopened.ReadSnapshot().Cast.Round;
            restoredNames = reopened.ReadSnapshot().Cast.Roles.Select(role => role.DisplayName).ToArray();
            restoredVoices = reopened.ReadSnapshot().Cast.Roles
                .Select(role => reopened.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Voice.VoiceId).ToArray();
        });
        await reopened.ResumeConversionAsync(CancellationToken.None, capture).WaitAsync(Wait);

        Assert.Equal(3, restoredRound);
        Assert.Equal(frozenNames, restoredNames!);
        Assert.Equal(frozenVoices, restoredVoices!);
    }

    [Fact]
    public async Task A_snapshot_without_a_cast_round_resumes_as_round_zero()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-absent-cast-round");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string snapshotPath = ready.Tree.Snapshot;
        string recoveryPath = ready.Tree.Recovery;
        string[] frozenNames = ready.Workflow.ReadSnapshot().Cast.Roles
            .Select(role => role.DisplayName).ToArray();
        string[] frozenVoices = ready.Workflow.ReadSnapshot().Cast.Roles
            .Select(role => ready.Workflow.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Voice.VoiceId)
            .ToArray();

        JsonNode snapshot = ConversionTestSupport.ReadNode(snapshotPath);
        Assert.True(snapshot.AsObject().Remove("cast_round"));
        ConversionTestSupport.WriteJson(snapshotPath, snapshot);
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(snapshotPath));
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        Assert.NotNull(reopened.ReadSnapshot().Unfinished);

        int? restoredRound = null;
        string[]? restoredNames = null;
        string[]? restoredVoices = null;
        var capture = new InlineProgress(report =>
        {
            if (report.Stage != "synthesizing" || restoredRound is not null)
                return;
            restoredRound = reopened.ReadSnapshot().Cast.Round;
            restoredNames = reopened.ReadSnapshot().Cast.Roles.Select(role => role.DisplayName).ToArray();
            restoredVoices = reopened.ReadSnapshot().Cast.Roles
                .Select(role => reopened.ReadSnapshot().Cast.StateOf(role)!.Assignment!.Voice.VoiceId).ToArray();
        });
        await reopened.ResumeConversionAsync(CancellationToken.None, capture).WaitAsync(Wait);

        Assert.Equal(0, restoredRound);
        Assert.Equal(frozenNames, restoredNames!);
        Assert.Equal(frozenVoices, restoredVoices!);
    }
}
