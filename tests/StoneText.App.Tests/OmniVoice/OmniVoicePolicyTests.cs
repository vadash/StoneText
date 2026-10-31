using StoneText.App.OmniVoice;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// OmniVoice's declared policy at the two seams that read it: the provider says a failure may be
/// retried, its designed voices may never serve as a fallback voice, and a cast using it needs no
/// fallback rows. The cast therefore refuses an OmniVoice voice for both fallback rows.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class OmniVoicePolicyTests
{
    [Fact]
    public void The_description_declares_retryable_failures_without_fallback_voices()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-policy-description");
        using var provider = new OmniVoiceProvider(fixture.Options());
        var providers = new TtsProviderRegistry(provider);

        TtsProviderDescription description = providers.Description("omnivoice")!;
        var synthesisFailure = new TtsFailedException(
            "the worker stopped mid-chunk", TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);

        Assert.True(ProviderPolicy.FailureMayBeRetried(description, synthesisFailure));
        Assert.False(ProviderPolicy.MayServeAsFallback(description));
        Assert.False(ProviderPolicy.RequiresFallbackVoices(description));
    }

    [Fact]
    public void Its_voices_are_refused_for_both_fallback_rows()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-policy-fallback");
        using var provider = new OmniVoiceProvider(fixture.Options());
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("omnivoice-policy-fallback"),
            provider,
            assignVoices: false,
            extraProviders: [ScriptedProviderDescriptions.OfflineCastingProvider()]);
        BookWorkflow workflow = ready.Workflow;
        TtsCatalogResult catalog = workflow.ReadSnapshot().Catalog!;
        VoiceReference designedVoice = catalog.Records
            .First(record => record.Reference.Provider == "omnivoice").Reference;
        CastRole female = workflow.ReadSnapshot().Cast.Roles
            .Single(role => role.Kind == CastRoleKind.FallbackFemale);
        CastRole male = workflow.ReadSnapshot().Cast.Roles
            .Single(role => role.Kind == CastRoleKind.FallbackMale);

        ArgumentException femaleRefusal = Assert.Throws<ArgumentException>(
            () => workflow.AssignVoice(female, designedVoice));
        ArgumentException maleRefusal = Assert.Throws<ArgumentException>(
            () => workflow.AssignVoice(male, designedVoice));

        Assert.Contains("only holds a female fallback voice", femaleRefusal.Message, StringComparison.Ordinal);
        Assert.Contains("only holds a male fallback voice", maleRefusal.Message, StringComparison.Ordinal);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(female)?.Assignment);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(male)?.Assignment);
    }
}
