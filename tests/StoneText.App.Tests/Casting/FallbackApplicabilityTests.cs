using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The fallback-applicability answer at its seam: which reserved row an assigned voice falls back
/// to. Only a voice on a provider that needs the network has a fallback; the catalog gender picks
/// the row, and a voice the catalog does not carry takes the female row.
/// </summary>
public sealed class FallbackApplicabilityTests
{
    private static readonly VoiceReference EdgeFemale = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference EdgeMale = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference EdgeMissing = new("edge", "en-US-VanishedNeural");
    private static readonly VoiceReference OfflineFemale = new(
        ScriptedProviderDescriptions.WavProviderId,
        ScriptedProviderDescriptions.FemaleFallbackVoice);

    private static readonly TtsProviderRegistry Providers = new(
        new ScriptedProvider(Catalog(), NoSynthesis, ScriptedProviderDescriptions.Edge),
        ScriptedProviderDescriptions.OfflineCastingProvider());

    [Fact]
    public void No_assignment_has_no_fallback_kind() =>
        Assert.Null(VoiceAssignability.FallbackKindFor(null, Catalog(), Providers));

    [Fact]
    public void An_offline_provider_has_no_fallback_kind() =>
        Assert.Null(VoiceAssignability.FallbackKindFor(Assignment(OfflineFemale), Catalog(), Providers));

    [Fact]
    public void An_online_voice_the_catalog_calls_male_falls_back_to_the_male_row() =>
        Assert.Equal(
            CastRoleKind.FallbackMale,
            VoiceAssignability.FallbackKindFor(Assignment(EdgeMale), Catalog(), Providers));

    [Fact]
    public void An_online_voice_the_catalog_calls_female_falls_back_to_the_female_row() =>
        Assert.Equal(
            CastRoleKind.FallbackFemale,
            VoiceAssignability.FallbackKindFor(Assignment(EdgeFemale), Catalog(), Providers));

    [Fact]
    public void An_online_voice_absent_from_the_catalog_falls_back_to_the_female_row() =>
        Assert.Equal(
            CastRoleKind.FallbackFemale,
            VoiceAssignability.FallbackKindFor(Assignment(EdgeMissing), Catalog(), Providers));

    private static CastAssignment Assignment(VoiceReference voice) => new(voice, VoiceProvenance.Manual);

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        throw new NotSupportedException("A casting test never synthesizes.");

    private static TtsCatalogResult Catalog() => new(
        [
            Record(EdgeFemale, VoiceGender.Female),
            Record(EdgeMale, VoiceGender.Male),
            Record(OfflineFemale, VoiceGender.Female),
        ],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(VoiceReference voice, VoiceGender gender) => new(
        voice,
        BuiltIn: true,
        voice.VoiceId,
        Description: null,
        gender,
        VoiceAccent.Us,
        SourceRevision: "fixture-catalog-1",
        Available: true,
        ProblemReason: null);
}
