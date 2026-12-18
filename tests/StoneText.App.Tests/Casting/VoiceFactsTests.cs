using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The one join over the voice facts the cast reads together: the provider's availability with
/// its reason, the voice's catalog record, and the provider's two fallback declarations. Each
/// shape below mirrors one caller: the readiness and guard refusal read availability, the
/// picker and reservation read the record, and the reservation reads the fallback policies.
/// </summary>
public sealed class VoiceFactsTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Offline = new("phonon", "offline-voice");

    [Fact]
    public void An_unavailable_provider_reports_its_reason_with_no_fallback_service()
    {
        var providers = new TtsProviderRegistry(Fake("edge", Available: false, reason: "Edge is not installed."));
        var catalog = Catalog(Record(Aria, VoiceGender.Female));

        VoiceFacts.VoiceFact facts = VoiceFacts.For(Aria, catalog, providers);

        Assert.False(facts.ProviderAvailable);
        Assert.Equal("Edge is not installed.", facts.AvailabilityReason);
        Assert.Same(catalog.Records[0], facts.Record);
        Assert.False(facts.MayServeAsFallback);
        Assert.True(facts.RequiresFallbackVoices);
    }

    [Fact]
    public void A_missing_record_reports_no_record_while_availability_still_answers()
    {
        var providers = new TtsProviderRegistry(Fake("edge"));
        var catalog = Catalog(Record(new VoiceReference("edge", "en-US-OtherNeural"), VoiceGender.Male));

        VoiceFacts.VoiceFact facts = VoiceFacts.For(Aria, catalog, providers);

        Assert.True(facts.ProviderAvailable);
        Assert.Null(facts.Record);
        Assert.False(facts.MayServeAsFallback);
        Assert.True(facts.RequiresFallbackVoices);
    }

    [Fact]
    public void A_fallback_provider_reports_its_policy_beside_the_matching_record()
    {
        var providers = new TtsProviderRegistry(
            Fake("edge"),
            Fake(
                "phonon",
                policy: new TtsProviderPolicy(
                    FailureMayBeRetried: false,
                    MayServeAsFallback: true,
                    RequiresFallbackVoices: false)));
        var catalog = Catalog(Record(Offline, VoiceGender.Female));

        VoiceFacts.VoiceFact facts = VoiceFacts.For(Offline, catalog, providers);

        Assert.True(facts.ProviderAvailable);
        Assert.Same(catalog.Records[0], facts.Record);
        Assert.True(facts.MayServeAsFallback);
        Assert.False(facts.RequiresFallbackVoices);
    }

    [Fact]
    public void A_repeated_catalog_reference_resolves_to_the_first_record()
    {
        var providers = new TtsProviderRegistry(Fake("edge"));
        VoiceCatalogRecord first = Record(Aria, VoiceGender.Female);
        VoiceCatalogRecord second = Record(Aria, VoiceGender.Male);
        var catalog = Catalog(first, second);

        Assert.Same(first, VoiceFacts.RecordFor(catalog, Aria));
        Assert.Same(first, VoiceFacts.For(Aria, catalog, providers).Record);
    }

    [Fact]
    public void An_undescribed_provider_is_available_with_no_policy_and_no_record()
    {
        var catalog = Catalog(Record(Aria, VoiceGender.Female));

        VoiceFacts.VoiceFact facts = VoiceFacts.For(new VoiceReference("ghost", "ghost-voice"), catalog, TtsProviderRegistry.Empty);

        Assert.True(facts.ProviderAvailable);
        Assert.Null(facts.AvailabilityReason);
        Assert.Null(facts.Record);
        Assert.False(facts.MayServeAsFallback);
        Assert.False(facts.RequiresFallbackVoices);
    }

    private static TtsCatalogResult Catalog(params VoiceCatalogRecord[] records) =>
        new(records, "fixture-catalog", DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(VoiceReference voice, VoiceGender gender) =>
        new(
            voice,
            BuiltIn: true,
            voice.VoiceId,
            Description: null,
            gender,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog",
            Available: true,
            ProblemReason: null);

    private static FakeProvider Fake(
        string providerId,
        bool Available = true,
        string? reason = null,
        TtsProviderPolicy? policy = null) =>
        new FakeProvider(
            new TtsProviderDescription(
                providerId,
                OnlineRequired: true,
                EdgeProvider.ChunkLimitCharacters,
                EdgeProvider.NativeFormat,
                Device: null,
                RuntimeRevision: "fixture-runtime",
                UsableConcurrency: 1,
                SupportedControls: [],
                Available,
                reason,
                policy ?? new TtsProviderPolicy(
                    FailureMayBeRetried: true,
                    MayServeAsFallback: false,
                    RequiresFallbackVoices: true)));

    private sealed class FakeProvider(TtsProviderDescription description) : ITtsProvider
    {
        public TtsProviderDescription Describe() => description;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            new([], "fixture-catalog", DateTimeOffset.UnixEpoch);

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request,
            TtsSynthesisSettings settings,
            CancellationToken cancellation) =>
            throw new NotSupportedException("The voice-facts tests never synthesize.");
    }
}
