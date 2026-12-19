using System.Text.Json.Nodes;
using StoneText.App.Conversion;
using StoneText.App.OmniVoice;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The workflow-level OmniVoice proofs: a conversion freezes the provider's CUDA device and its
/// own runtime revision in the synthesis identity, and a resume where the provider reports a
/// different revision refuses with the runtime_revision mismatch rather than mixing audio. A
/// worker failure that a retry might not repeat is retried exactly once, and the same resident
/// process serves both attempts.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed partial class OmniVoiceWorkflowTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task A_conversion_freezes_the_cuda_device_and_runtime_revision_and_a_changed_revision_refuses_resume()
    {
        (OmniVoiceFixture fixture, OmniVoiceProvider provider, ReadyWorkflow ready) =
            CreateReadyConversion("omnivoice-resume");
        using (provider)
        {
            using var cancellation = new CancellationTokenSource();
            var progress = new InlineProgress(report =>
            {
                if (report.Stage == "synthesizing" && report.CompletedChunks >= 2)
                    cancellation.Cancel();
            });
            Task run = ready.Workflow.StartConversionAsync(cancellation.Token, progress);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait));
            Assert.Equal(2, ready.Workflow.ReadSnapshot().Conversion.CompletedChunks);

            JsonNode section = SnapshotSection(ready.Tree.Snapshot, "omnivoice");
            Assert.Equal("cuda", section["device"]!.GetValue<string>());
            Assert.Equal(OmniVoiceFixture.RuntimeRevision, section["runtime_revision"]!.GetValue<string>());
        }

        var changed = new OmniVoiceProvider(fixture.Options() with { RuntimeRevision = "sha256:changed-runtime" });
        using (changed)
        {
            BookWorkflow reopened = ReadyWorkflow.Open(
                ready.DataRoot,
                changed,
                requestedConcurrency: 1,
                extraProviders: [ScriptedProviderDescriptions.OfflineCastingProvider()]);

            ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
                () => reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(Wait));

            Assert.True(failure.IsMismatch);
            Assert.Equal(ConversionStage.Synthesis, failure.Stage);
            Assert.Contains("runtime_revision", failure.Reason, StringComparison.Ordinal);
            Assert.Contains(OmniVoiceFixture.RuntimeRevision, failure.Reason, StringComparison.Ordinal);
            Assert.Contains("sha256:changed-runtime", failure.Reason, StringComparison.Ordinal);
            Assert.Empty(fixture.LogEntries().Where(entry => entry.Event == "request").Skip(2).ToArray());
        }
    }

    private static (OmniVoiceFixture Fixture, OmniVoiceProvider Provider, ReadyWorkflow Ready) CreateReadyConversion(
        string caseName, string? failMarker = null)
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage(caseName, failMarker);
        // These proofs are about retry and identity, not width: one resident worker makes the
        // chunk boundary and the retry's process reuse deterministic.
        var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 1 });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory(caseName + "-ready"),
            provider,
            requestedConcurrency: 1,
            voiceProvider: OmniVoiceProvider.ProviderId,
            voiceIds: RoleVoice,
            extraProviders: [ScriptedProviderDescriptions.OfflineCastingProvider()]);
        return (fixture, provider, ready);
    }

    /// <summary>One distinct OmniVoice designed voice per speaking role the ready book holds.</summary>
    private static string RoleVoice(CastRole role)
    {
        if (role.Kind == CastRoleKind.Narrator)
            return "stone-elowen";
        if (role.Kind == CastRoleKind.UnknownSpeaker)
            return "stone-callum";
        return "stone-iris";
    }

    private static JsonNode SnapshotSection(string snapshotPath, string providerId) =>
        ConversionTestSupport.ReadNode(snapshotPath)["synthesis"]!["providers"]!.AsArray()
            .Single(node => node!["provider_id"]!.GetValue<string>() == providerId)!;
}
