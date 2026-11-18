using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// Volatile per-provider exclusion at the public BookWorkflow seam: an excluded provider never
/// supplies a Randomize or preview voice, a manual choice of its voices still works and survives
/// the next excluded pass, and an empty pool blocks with the existing line instead of re-enabling
/// the provider. The fixture bans the Edge character voices so the OmniVoice provider is the only
/// eligible pool, which makes the exclusion the single variable between the passing and blocked
/// presses.
/// </summary>
public sealed partial class AutomaticCastingTests
{
    private const string ExcludedOmniId = "omnivoice";

    private static readonly VoiceReference EdgeFemale = new("edge", "edge-female");
    private static readonly VoiceReference EdgeMale = new("edge", "edge-male");
    private static readonly VoiceReference OmniFemale = new(ExcludedOmniId, "omni-female");
    private static readonly VoiceReference OmniMale = new(ExcludedOmniId, "omni-male");

    private static TtsCatalogResult ExcludedCatalog(string providerId, params (string VoiceId, VoiceGender Gender)[] voices) => new(
        [.. voices.Select(voice => new VoiceCatalogRecord(
            new VoiceReference(providerId, voice.VoiceId),
            BuiltIn: true,
            voice.VoiceId,
            Description: null,
            voice.Gender,
            VoiceAccent.Us,
            SourceRevision: "fixture-excluded-providers",
            Available: true,
            ProblemReason: null))],
        "fixture-excluded-providers",
        DateTimeOffset.UnixEpoch);

    private static TtsSynthesisResult NeverSynthesize(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        throw new NotSupportedException("A casting test never synthesizes.");

    private static BookWorkflow ExcludedProviderWorkflow(string caseDirectory, IReadOnlySet<VoiceReference> banned)
    {
        var edge = new ScriptedProvider(
            ExcludedCatalog(
                "edge",
                ("edge-female", VoiceGender.Female),
                ("edge-male", VoiceGender.Male),
                ("edge-narrator", VoiceGender.Male),
                ("edge-unknown", VoiceGender.Male)),
            NeverSynthesize,
            ScriptedProviderDescriptions.Online("edge"));
        var omni = new ScriptedProvider(
            ExcludedCatalog(
                ExcludedOmniId,
                ("omni-female", VoiceGender.Female),
                ("omni-male", VoiceGender.Male)),
            NeverSynthesize,
            ScriptedProviderDescriptions.Online(ExcludedOmniId));
        BookWorkflow workflow = AnalyzedWorkflow(
            caseDirectory, DialogueEpub(caseDirectory), "booknlp_output_proximity",
            new TtsProviderRegistry(edge, omni, ScriptedProviderDescriptions.OfflineCastingProvider()),
            () => banned);
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.Narrator), new VoiceReference("edge", "edge-narrator"), CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.UnknownSpeaker), new VoiceReference("edge", "edge-unknown"), CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackFemale), FemaleFallback, CastingChoices.None);
        workflow.AssignVoice(FixedRole(workflow, CastRoleKind.FallbackMale), MaleFallback, CastingChoices.None);
        return workflow;
    }

    [Fact]
    public void Excluding_omnivoice_assigns_no_omnivoice_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("excluded-omni-no-omni-voice");
        BookWorkflow workflow = ExcludedProviderWorkflow(caseDirectory, new HashSet<VoiceReference>());

        AutoCastResult result = workflow.Randomize(new CastingChoices(AllAccents) { ExcludedProviders = new HashSet<string> { ExcludedOmniId } });

        Assert.Equal(3, result.FilledCount);
        Assert.Equal(0, result.BlockedCount);
        Assert.All(
            AssignmentsOfRecords(workflow, ["1", "2", "3"]),
            assignment => Assert.Equal("edge", assignment.Voice.Provider));
    }

    [Fact]
    public void Excluding_the_only_eligible_provider_blocks_every_character_with_the_existing_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("excluded-omni-blocks");
        var banned = new HashSet<VoiceReference> { EdgeFemale, EdgeMale };
        BookWorkflow workflow = ExcludedProviderWorkflow(caseDirectory, banned);

        var choices = new CastingChoices(AllAccents)
        {
            Banned = banned,
            ExcludedProviders = new HashSet<string> { ExcludedOmniId },
        };
        RandomizeOffer preview = workflow.PreviewRandomize(choices)!;

        Assert.Equal(0, preview.Plan.FilledCount);
        Assert.Equal(3, preview.Plan.BlockedCount);
        Assert.All(
            preview.Plan.Blocked,
            block => Assert.Contains("No eligible voice", block.Reason, StringComparison.Ordinal));
        AutoCastResult result = workflow.Randomize(choices);

        Assert.Equal(0, result.FilledCount);
        Assert.Equal(3, result.BlockedCount);
        Assert.All(
            result.Blocked,
            block => Assert.Contains("No eligible voice", block.Reason, StringComparison.Ordinal));
        Assert.All(
            workflow.ReadSnapshot().Cast.RoleStates.Where(state => state.Role.Kind == CastRoleKind.Character),
            state => Assert.Null(state.Assignment));
    }

    [Fact]
    public void A_press_without_an_exclusion_recasts_after_an_excluded_press_blocked()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("excluded-omni-volatile");
        var banned = new HashSet<VoiceReference> { EdgeFemale, EdgeMale };
        BookWorkflow workflow = ExcludedProviderWorkflow(caseDirectory, banned);

        AutoCastResult blocked = workflow.Randomize(new CastingChoices(AllAccents)
        {
            Banned = banned,
            ExcludedProviders = new HashSet<string> { ExcludedOmniId },
        });
        AutoCastResult recast = workflow.Randomize(new CastingChoices(AllAccents) { Banned = banned });

        Assert.Equal(3, blocked.BlockedCount);
        Assert.Equal(3, recast.FilledCount);
        Assert.Equal(0, recast.BlockedCount);
        Assert.All(
            AssignmentsOfRecords(workflow, ["1", "2", "3"]),
            assignment => Assert.Equal(ExcludedOmniId, assignment.Voice.Provider));
    }

    [Fact]
    public void A_manual_omnivoice_choice_survives_an_excluded_randomize_while_other_roles_block()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("excluded-omni-manual-kept");
        var banned = new HashSet<VoiceReference> { EdgeFemale, EdgeMale };
        BookWorkflow workflow = ExcludedProviderWorkflow(caseDirectory, banned);
        CastRole baker = Role(workflow, "2");

        workflow.AssignVoice(baker, OmniFemale, CastingChoices.None);

        AutoCastResult result = workflow.Randomize(new CastingChoices(AllAccents)
        {
            Banned = banned,
            ExcludedProviders = new HashSet<string> { ExcludedOmniId },
        });

        Assert.Equal(0, result.FilledCount);
        Assert.Equal(2, result.BlockedCount);
        Assert.Equal(
            new CastAssignment(OmniFemale, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(baker)?.Assignment);
        Assert.DoesNotContain(result.Blocked, block => block.Role.RoleKey == baker.RoleKey);
    }

    [Fact]
    public void A_manual_steal_replans_the_stranded_holder_without_the_excluded_provider()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("excluded-omni-repair");
        BookWorkflow workflow = ExcludedProviderWorkflow(caseDirectory, new HashSet<VoiceReference>());
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ExcludedOmniId };

        workflow.Randomize(new CastingChoices(AllAccents));
        CastRole thief = Role(workflow, "1");
        CastRole holder = Role(workflow, "2");
        VoiceReference taken = workflow.ReadSnapshot().Cast.StateOf(holder)!.Assignment!.Voice;

        workflow.AssignVoice(thief, taken, CastingChoices.None with { ExcludedProviders = excluded });

        Assert.Equal(
            new CastAssignment(taken, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(thief)?.Assignment);
        CastAssignment? stranded = workflow.ReadSnapshot().Cast.StateOf(holder)?.Assignment;
        Assert.NotNull(stranded);
        Assert.Equal(VoiceProvenance.Automatic, stranded!.Provenance);
        Assert.Equal("edge", stranded.Voice.Provider);
        Assert.NotEqual(taken, stranded.Voice);
    }
}
