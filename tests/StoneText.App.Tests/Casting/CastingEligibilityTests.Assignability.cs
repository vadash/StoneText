using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The manual-assignability half of the module directly: one assess per role and voice answers the
/// guard's refusal and the picker's mark from one facts pass, in the order provider availability,
/// fallback reservation, fallback scope, another role's hold, eligible. Each case pins the reason
/// the user sees, so a mark and its refusal can never disagree.
/// </summary>
public sealed partial class CastingEligibilityTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference OfflineFemale = new("phonon", "offline-female");
    private static readonly VoiceReference OfflineMale = new("phonon", "offline-male");

    private static readonly CastRole Narrator = new(CastRoleKind.Narrator, null, "Narrator", 0, null);
    private static readonly CastRole FallbackFemale = new(CastRoleKind.FallbackFemale, null, "Fallback female", 0, null);
    private static readonly CastRole Tom = new(CastRoleKind.Character, "1", "Tom", 2, null);

    private static TtsProviderRegistry Registry(TtsProviderDescription description) =>
        new(new FakeProvider(description));

    private static TtsProviderDescription Description(
        string provider,
        bool available = true,
        string? reason = null,
        TtsProviderPolicy? policy = null) => new(
            provider,
            OnlineRequired: false,
            ChunkLimitCharacters: 1200,
            new TtsAudioFormat("wav", sampleRateHz: 24000, channels: 1, bitsPerSample: 16),
            Device: null,
            RuntimeRevision: "fixture-runtime",
            UsableConcurrency: 1,
            SupportedControls: [],
            Available: available,
            AvailabilityReason: reason,
            Policy: policy ?? TtsProviderPolicy.None);

    private static TtsCatalogResult AssignabilityCatalog() => new(
        [
            Record(Aria, VoiceGender.Female, VoiceAccent.Us),
            Record(OfflineFemale, VoiceGender.Female, VoiceAccent.Us),
            Record(OfflineMale, VoiceGender.Male, VoiceAccent.Us),
        ],
        "fixture-casting-eligibility",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(VoiceReference voice, VoiceGender gender, VoiceAccent accent) => new(
        voice,
        BuiltIn: true,
        voice.VoiceId,
        Description: null,
        gender,
        accent,
        SourceRevision: "fixture-casting-eligibility",
        Available: true,
        ProblemReason: null);

    private static CastSnapshot Snapshot(
        TtsCatalogResult? catalog,
        params (CastRole Role, VoiceReference? Voice)[] states) => new(
            [.. states.Select(state => state.Role)],
            [.. states.Select(state => new CastRoleState(
                state.Role,
                state.Voice is { } voice ? new CastAssignment(voice, VoiceProvenance.Manual) : null,
                Problem: null))],
            new CastReadiness(true, []),
            Round: 0,
            catalog,
            AllAccents);

    [Fact]
    public void An_unavailable_provider_is_refused_with_its_reason_and_marked_unavailable()
    {
        TtsProviderRegistry providers = Registry(Description("edge", available: false, reason: "Edge is offline."));
        CastSnapshot snapshot = Snapshot(AssignabilityCatalog(), (Tom, null));

        CastingEligibility.VoiceVerdict verdict = CastingEligibility.Assess(Tom, Aria, snapshot, providers);

        Assert.Equal("Edge is offline.", verdict.Refusal?.Reason);
        Assert.Equal("voice", verdict.Refusal?.ParameterName);
        Assert.Equal(VoiceMarkKind.Unavailable, verdict.Mark.Kind);
        Assert.Equal("Edge is offline.", verdict.Mark.Reason);
    }

    [Fact]
    public void A_fallback_owned_voice_is_reserved_to_its_row()
    {
        TtsProviderRegistry providers = Registry(Description("edge"));
        CastSnapshot snapshot = Snapshot(AssignabilityCatalog(), (FallbackFemale, OfflineFemale), (Tom, null));

        CastingEligibility.VoiceVerdict verdict =
            CastingEligibility.Assess(Tom, OfflineFemale, snapshot, providers);

        Assert.Equal(
            "The voice phonon/offline-female is reserved for the Fallback female role.",
            verdict.Refusal?.Reason);
        Assert.Equal(VoiceMarkKind.Reserved, verdict.Mark.Kind);
        Assert.Equal("Fallback female", verdict.Mark.Holder);
        Assert.Equal(verdict.Refusal?.Reason, verdict.Mark.Reason);
    }

    [Fact]
    public void A_fallback_row_refuses_a_voice_outside_its_scope()
    {
        TtsProviderRegistry providers = Registry(Description("edge"));
        CastSnapshot snapshot = Snapshot(AssignabilityCatalog(), (FallbackFemale, null));

        CastingEligibility.VoiceVerdict verdict =
            CastingEligibility.Assess(FallbackFemale, Aria, snapshot, providers);

        Assert.Equal(
            "The Fallback female role only holds a female fallback voice.",
            verdict.Refusal?.Reason);
        Assert.Equal(VoiceMarkKind.OutOfScope, verdict.Mark.Kind);
        Assert.Null(verdict.Mark.Holder);
        Assert.Equal(verdict.Refusal?.Reason, verdict.Mark.Reason);
    }

    [Fact]
    public void A_voice_another_role_holds_is_marked_held_without_a_refusal()
    {
        TtsProviderRegistry providers = Registry(Description("edge"));
        CastSnapshot snapshot = Snapshot(AssignabilityCatalog(), (Narrator, Aria), (Tom, null));

        CastingEligibility.VoiceVerdict verdict = CastingEligibility.Assess(Tom, Aria, snapshot, providers);

        Assert.Null(verdict.Refusal);
        Assert.Equal(VoiceMarkKind.Held, verdict.Mark.Kind);
        Assert.Equal("Narrator", verdict.Mark.Holder);
        Assert.Null(verdict.Mark.Reason);
    }

    [Fact]
    public void An_available_unheld_in_scope_voice_is_eligible()
    {
        TtsProviderRegistry providers = Registry(Description("edge"));
        CastSnapshot snapshot = Snapshot(AssignabilityCatalog(), (FallbackFemale, OfflineFemale), (Tom, null));

        CastingEligibility.VoiceVerdict verdict = CastingEligibility.Assess(Tom, Aria, snapshot, providers);

        Assert.Null(verdict.Refusal);
        Assert.Equal(VoiceMarkKind.Eligible, verdict.Mark.Kind);
        Assert.Null(verdict.Mark.Holder);
        Assert.Null(verdict.Mark.Reason);
    }

    private sealed class FakeProvider(TtsProviderDescription description) : ITtsProvider
    {
        public TtsProviderDescription Describe() => description;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            throw new NotSupportedException("An assignability test never reads a provider catalog.");

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("An assignability test never synthesizes.");
    }
}
