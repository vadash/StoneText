using System.Text.Json.Nodes;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Resuming a conversion whose snapshot froze a per-role speed: the restored cast assignment
/// carries the frozen factor, so the resumed book reads with the speed it froze.
/// </summary>
public sealed partial class ConversionResumeTests
{
    [Fact]
    public async Task A_snapshot_speed_survives_recovery_restore()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("recovery-speed");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string snapshotPath = ready.Tree.Snapshot;
        string recoveryPath = ready.Tree.Recovery;

        JsonNode snapshot = ConversionTestSupport.ReadNode(snapshotPath);
        JsonObject narrator = snapshot["assignments"]!.AsArray()
            .Select(assignment => assignment!.AsObject())
            .Single(assignment => assignment["role"]!.GetValue<string>() == "narrator");
        narrator["speed"] = 1.15;
        ConversionTestSupport.WriteJson(snapshotPath, snapshot);
        JsonNode recovery = ConversionTestSupport.ReadNode(recoveryPath);
        recovery["snapshot_sha256"] = ConversionTestSupport.Sha256Of(File.ReadAllBytes(snapshotPath));
        ConversionTestSupport.WriteJson(recoveryPath, recovery);

        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, provider);
        Assert.NotNull(reopened.ReadSnapshot().Unfinished);

        bool captured = false;
        double? restoredSpeed = null;
        var capture = new InlineProgress(report =>
        {
            if (report.Stage != "synthesizing" || captured)
                return;
            captured = true;
            CastRole narratorRole = reopened.ReadSnapshot().Cast.Roles
                .Single(role => role.Kind == CastRoleKind.Narrator);
            restoredSpeed = reopened.ReadSnapshot().Cast.StateOf(narratorRole)?.Assignment?.Speed;
        });
        await reopened.ResumeConversionAsync(CancellationToken.None, capture).WaitAsync(Wait);

        Assert.True(captured);
        Assert.Equal(1.15, restoredSpeed);
    }
}
