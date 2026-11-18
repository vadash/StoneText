using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The fallback reservation at the cast seam: both reserved offline voices are required for
/// readiness whatever providers the cast uses, because every cast must be able to fall back.
/// Distinctness is never required, so two roles may share one voice and the cast is still ready.
/// </summary>
public sealed class FallbackReadinessTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Jenny = new("edge", "en-US-JennyNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference FemaleFallback =
        new(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback =
        new(ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.MaleFallbackVoice);

    /// <summary>
    /// A ready book whose Edge provider publishes four voices with the genders the fallback choice
    /// depends on, plus the offline provider that publishes the two reserved voices. The cast is
    /// left empty so each test assigns exactly the rows it is about.
    /// </summary>
    private static ReadyWorkflow EdgeBook(string caseDirectory)
    {
        var edge = new ScriptedProvider(
            EdgeCatalog(),
            (_, _, _) => throw new NotSupportedException("A casting test never synthesizes."));
        return ReadyWorkflow.Create(caseDirectory, edge, assignVoices: false);
    }

    private static TtsCatalogResult EdgeCatalog() => new(
        [
            Record(Aria, VoiceGender.Female),
            Record(Jenny, VoiceGender.Female),
            Record(Ryan, VoiceGender.Male),
            Record(NoGender, VoiceGender.Unknown),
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

    private static CastRole Role(BookWorkflow workflow, CastRoleKind kind) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == kind);

    private static CastRole Character(BookWorkflow workflow) =>
        workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Character);

    private static void AssignSpeakingCast(BookWorkflow workflow, VoiceReference narrator, VoiceReference unknown)
    {
        workflow.AssignVoice(Role(workflow, CastRoleKind.Narrator), narrator, CastingChoices.None);
        workflow.AssignVoice(Role(workflow, CastRoleKind.UnknownSpeaker), unknown, CastingChoices.None);
        workflow.AssignVoice(Character(workflow), NoGender, CastingChoices.None);
    }

    private static void AssignFallbackRows(BookWorkflow workflow)
    {
        workflow.AssignVoice(Role(workflow, CastRoleKind.FallbackFemale), FemaleFallback, CastingChoices.None);
        workflow.AssignVoice(Role(workflow, CastRoleKind.FallbackMale), MaleFallback, CastingChoices.None);
    }

    [Fact]
    public void An_edge_cast_with_both_reservations_empty_is_not_ready_and_names_both_reservations()
    {
        BookWorkflow workflow = EdgeBook(WorkPaths.NewCaseDirectory("fallback-reservation-missing")).Workflow;
        AssignSpeakingCast(workflow, Aria, Jenny);

        CastReadiness readiness = workflow.ReadSnapshot().Cast.Readiness;

        Assert.False(readiness.Complete);
        Assert.Equal(
            [
                (CastRoleKind.FallbackFemale, "Fallback female has no fallback voice chosen yet."),
                (CastRoleKind.FallbackMale, "Fallback male has no fallback voice chosen yet."),
            ],
            readiness.Problems.Select(problem => (problem.Role.Kind, problem.Reason)).ToArray());
    }

    [Fact]
    public void An_edge_cast_is_ready_once_both_reserved_voices_are_chosen()
    {
        BookWorkflow workflow = EdgeBook(WorkPaths.NewCaseDirectory("fallback-reservation-filled")).Workflow;
        AssignSpeakingCast(workflow, Aria, Jenny);

        AssignFallbackRows(workflow);

        CastReadiness readiness = workflow.ReadSnapshot().Cast.Readiness;
        Assert.True(readiness.Complete);
        Assert.Empty(readiness.Problems);
    }

    [Fact]
    public void A_cast_entirely_on_phonon_still_requires_both_reservations()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("fallback-not-needed");
        var phonon = ScriptedProviderDescriptions.OfflineCastingProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Male),
                (ReadyBook.UnknownVoice, VoiceGender.Unknown),
                (ReadyBook.TomVoice, VoiceGender.Male),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)));
        BookWorkflow workflow = ReadyWorkflow.Create(caseDirectory, phonon, assignVoices: false).Workflow;
        workflow.AssignVoice(Role(workflow, CastRoleKind.Narrator), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.NarratorVoice), CastingChoices.None);
        workflow.AssignVoice(Role(workflow, CastRoleKind.UnknownSpeaker), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.UnknownVoice), CastingChoices.None);
        workflow.AssignVoice(Character(workflow), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.TomVoice), CastingChoices.None);

        CastReadiness readiness = workflow.ReadSnapshot().Cast.Readiness;

        // The offline provider declares no fallback requirement, yet both rows are still required.
        Assert.False(readiness.Complete);
        Assert.Equal(
            [CastRoleKind.FallbackFemale, CastRoleKind.FallbackMale],
            readiness.Problems.Select(problem => problem.Role.Kind).ToArray());
    }

    [Fact]
    public void A_provider_that_declares_required_fallback_rows_changes_nothing_because_both_are_always_required()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("fallback-declared-offline");
        var declaring = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Male),
                (ReadyBook.UnknownVoice, VoiceGender.Unknown),
                (ReadyBook.TomVoice, VoiceGender.Male),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (TtsSynthesisRequest _, TtsSynthesisSettings _, CancellationToken _) =>
                throw new NotSupportedException("A casting test never synthesizes."),
            ScriptedProviderDescriptions.Wav with
            {
                Policy = new TtsProviderPolicy(
                    FailureMayBeRetried: false, MayServeAsFallback: true, RequiresFallbackVoices: true),
            });
        BookWorkflow workflow = ReadyWorkflow.Create(caseDirectory, declaring, assignVoices: false).Workflow;
        workflow.AssignVoice(Role(workflow, CastRoleKind.Narrator), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.NarratorVoice), CastingChoices.None);
        workflow.AssignVoice(Role(workflow, CastRoleKind.UnknownSpeaker), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.UnknownVoice), CastingChoices.None);
        workflow.AssignVoice(Character(workflow), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.TomVoice), CastingChoices.None);

        CastReadiness readiness = workflow.ReadSnapshot().Cast.Readiness;

        Assert.False(readiness.Complete);
        Assert.Equal(
            [CastRoleKind.FallbackFemale, CastRoleKind.FallbackMale],
            readiness.Problems.Select(problem => problem.Role.Kind).ToArray());
    }

    [Fact]
    public void A_repeated_voice_is_ready_because_distinctness_is_never_required()
    {
        BookWorkflow workflow = EdgeBook(WorkPaths.NewCaseDirectory("fallback-repeated-voice")).Workflow;
        // The narrator and the unknown speaker share one voice, and the character repeats it too.
        workflow.AssignVoice(Role(workflow, CastRoleKind.Narrator), Aria, CastingChoices.None);
        // The guard refuses a manual takeover, so the duplicate stored state is forced: the
        // readiness gate must still read a repeated voice as ready.
        workflow.ForceAssignment(Role(workflow, CastRoleKind.UnknownSpeaker), Aria);
        workflow.ForceAssignment(Character(workflow), Aria);
        AssignFallbackRows(workflow);

        CastReadiness readiness = workflow.ReadSnapshot().Cast.Readiness;

        Assert.True(readiness.Complete);
        Assert.Empty(readiness.Problems);
    }

    [Fact]
    public void An_edge_role_resolves_the_reserved_voice_of_its_own_gender_and_unknown_gender_takes_the_female_one()
    {
        BookWorkflow workflow = EdgeBook(WorkPaths.NewCaseDirectory("fallback-resolution-gender")).Workflow;
        workflow.AssignVoice(Role(workflow, CastRoleKind.Narrator), Ryan, CastingChoices.None);
        workflow.AssignVoice(Role(workflow, CastRoleKind.UnknownSpeaker), Aria, CastingChoices.None);
        workflow.AssignVoice(Character(workflow), NoGender, CastingChoices.None);
        AssignFallbackRows(workflow);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;

        Assert.Equal(MaleFallback, cast.StateOf(Role(workflow, CastRoleKind.Narrator))?.Fallback);
        Assert.Equal(FemaleFallback, cast.StateOf(Role(workflow, CastRoleKind.UnknownSpeaker))?.Fallback);
        // A voice whose catalog record names no gender has no truthful male reservation to fall
        // back on, so it takes the female one instead of being left without a fallback.
        Assert.Equal(FemaleFallback, cast.StateOf(Character(workflow))?.Fallback);
    }

    [Fact]
    public void A_voice_absent_from_the_catalog_takes_the_female_reservation()
    {
        BookWorkflow workflow = EdgeBook(WorkPaths.NewCaseDirectory("fallback-resolution-missing")).Workflow;
        var vanished = new VoiceReference("edge", "en-US-VanishedNeural");
        workflow.AssignVoice(Role(workflow, CastRoleKind.Narrator), vanished, CastingChoices.None);
        AssignFallbackRows(workflow);

        // A saved choice outlives its catalog record, so the voice has no gender to read. It takes
        // the female reservation rather than the male one or none at all.
        Assert.Equal(
            FemaleFallback,
            workflow.ReadSnapshot().Cast.StateOf(Role(workflow, CastRoleKind.Narrator))?.Fallback);
    }

    [Fact]
    public void A_phonon_role_has_no_fallback_because_its_provider_needs_no_network()
    {
        BookWorkflow workflow = EdgeBook(WorkPaths.NewCaseDirectory("fallback-resolution-phonon")).Workflow;
        VoiceReference phononNarrator = new(ScriptedProviderDescriptions.WavProviderId, ReadyBook.NarratorVoice);
        workflow.AssignVoice(Role(workflow, CastRoleKind.Narrator), phononNarrator, CastingChoices.None);
        AssignFallbackRows(workflow);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;

        Assert.Equal(phononNarrator, cast.StateOf(Role(workflow, CastRoleKind.Narrator))?.Assignment?.Voice);
        Assert.Null(cast.StateOf(Role(workflow, CastRoleKind.Narrator))?.Fallback);
    }

    [Fact]
    public void Two_edge_roles_of_the_same_gender_share_one_reserved_voice_and_readiness_stays_ready()
    {
        BookWorkflow workflow = EdgeBook(WorkPaths.NewCaseDirectory("fallback-shared")).Workflow;
        AssignSpeakingCast(workflow, Aria, Jenny);
        AssignFallbackRows(workflow);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;

        Assert.Equal(FemaleFallback, cast.StateOf(Role(workflow, CastRoleKind.Narrator))?.Fallback);
        Assert.Equal(FemaleFallback, cast.StateOf(Role(workflow, CastRoleKind.UnknownSpeaker))?.Fallback);
        Assert.True(cast.Readiness.Complete);
        Assert.Empty(cast.Readiness.Problems);
    }
}
