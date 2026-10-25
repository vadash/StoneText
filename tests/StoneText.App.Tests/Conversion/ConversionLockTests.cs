using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The unfinished-conversion lock: once the checkpoint lands, every import, analysis, review,
/// casting, and catalog change is refused by the workflow itself, while the cast and readiness
/// stay readable and unchanged.
/// </summary>
public sealed class ConversionLockTests
{
    [Fact]
    public async Task A_started_conversion_refuses_every_book_and_cast_change()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lock");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        BookWorkflow workflow = ready.Workflow;
        CastRole narrator = workflow.CastRoles[0];
        VoiceReference narratorVoice = workflow.Assignment(narrator)!.Voice;
        AnalysisResult analysis = workflow.CurrentAnalysis!;

        await workflow.StartConversionAsync(CancellationToken.None);

        Assert.True(workflow.IsConversionStarted);
        Assert.False(workflow.IsConversionInFlight);
        Assert.Throws<InvalidOperationException>(() => workflow.Import(ready.EpubPath));
        Assert.Throws<InvalidOperationException>(() => workflow.Analyze());
        Assert.Throws<InvalidOperationException>(() => workflow.RenameCharacter("1", "Renamed"));
        Assert.Throws<InvalidOperationException>(() => workflow.MergeCharacters("1", "2"));
        Assert.Throws<InvalidOperationException>(() => workflow.SetCastingPreference("1", CastingPreference.Male));
        Assert.Throws<InvalidOperationException>(
            () => workflow.AssignVoice(narrator, new VoiceReference(EdgeProvider.ProviderId, "en-US-GuyNeural")));
        Assert.Throws<InvalidOperationException>(() => workflow.AutoCast(new AccentSelection(true, true, false)));
        Assert.Throws<InvalidOperationException>(() => workflow.RecastAutomatic(new AccentSelection(true, true, false)));
        Assert.Throws<InvalidOperationException>(() => workflow.RefreshCatalog(CancellationToken.None));
        Assert.Throws<InvalidOperationException>(
            () => workflow.ForceAssignment(narrator, new VoiceReference(EdgeProvider.ProviderId, "en-US-GuyNeural")));
        Assert.Throws<InvalidOperationException>(() => workflow.SetCastingAccents(new AccentSelection(false, false, true)));

        // Nothing moved: the review, the cast order, the assignments, and the accent selection are
        // exactly the frozen state, and the reads stay available to the UI.
        Assert.Same(analysis, workflow.CurrentAnalysis);
        Assert.Equal(["narrator", "unknown-speaker", "1"], RoleKeys(workflow));
        Assert.Equal(narratorVoice, workflow.Assignment(narrator)!.Voice);
        Assert.True(workflow.Readiness.Complete);
        Assert.True(workflow.CastingAccents.Us);
        Assert.Equal(ConversionPhase.SynthesisComplete, workflow.ConversionStatus.Phase);
    }

    [Fact]
    public async Task A_conversion_that_failed_before_the_checkpoint_leaves_the_book_unlocked()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("conversion-lock-precheckpoint");
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider);
        Directory.CreateDirectory(Path.Combine(ready.WorkRoot, "snapshot.json"));

        await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.False(ready.Workflow.IsConversionStarted);
        ready.Workflow.RenameCharacter("1", "Renamed");
        Assert.Equal("Renamed", ready.Workflow.CurrentAnalysis!.Characters[0].DisplayName);
    }

    private static string[] RoleKeys(BookWorkflow workflow) =>
        workflow.CastRoles.Select(role => role.CharacterId ?? (role.Kind switch
        {
            CastRoleKind.Narrator => "narrator",
            _ => "unknown-speaker",
        })).ToArray();
}
