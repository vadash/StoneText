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
/// retried, its designed voices may serve as a fallback voice because it runs locally, and a cast
/// using it needs no fallback rows of its own. The cast therefore accepts an OmniVoice voice for a
/// fallback row of the same gender, while an Edge voice is still refused.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class OmniVoicePolicyTests
{
    [Fact]
    public void The_description_declares_retryable_failures_that_may_serve_as_fallback_voices()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-policy-description");
        using var provider = new OmniVoiceProvider(fixture.Options());
        var providers = new TtsProviderRegistry(provider);

        TtsProviderDescription description = providers.Description("omnivoice")!;
        var synthesisFailure = new TtsFailedException(
            "the worker stopped mid-chunk", TtsFailureKind.WorkerReported, TtsFailureCategory.Synthesis);

        Assert.True(ProviderPolicy.FailureMayBeRetried(description, synthesisFailure));
        Assert.True(ProviderPolicy.MayServeAsFallback(description));
        Assert.False(ProviderPolicy.RequiresFallbackVoices(description));
    }

    [Fact]
    public void Its_voices_are_accepted_for_both_fallback_rows_and_edge_voices_are_refused()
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
        CastRole female = workflow.ReadSnapshot().Cast.Roles
            .Single(role => role.Kind == CastRoleKind.FallbackFemale);
        CastRole male = workflow.ReadSnapshot().Cast.Roles
            .Single(role => role.Kind == CastRoleKind.FallbackMale);
        VoiceReference designedFemale = catalog.Records
            .First(record => record.Reference.Provider == "omnivoice" && record.Gender == VoiceGender.Female).Reference;
        VoiceReference designedMale = catalog.Records
            .First(record => record.Reference.Provider == "omnivoice" && record.Gender == VoiceGender.Male).Reference;
        var edgeVoice = new VoiceReference(
            StoneText.App.Edge.EdgeProvider.ProviderId, ReadyBook.NarratorVoice);

        ArgumentException edgeRefusal = Assert.Throws<ArgumentException>(
            () => workflow.AssignVoice(female, edgeVoice, CastingChoices.None));
        Assert.Contains("only holds a female fallback voice", edgeRefusal.Message, StringComparison.Ordinal);

        workflow.AssignVoice(female, designedFemale, CastingChoices.None);
        workflow.AssignVoice(male, designedMale, CastingChoices.None);

        Assert.Equal(new CastAssignment(designedFemale, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(female)?.Assignment);
        Assert.Equal(new CastAssignment(designedMale, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(male)?.Assignment);
    }
}
