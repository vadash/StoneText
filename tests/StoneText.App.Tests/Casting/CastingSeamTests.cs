using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// R10 at the ViewModel seam over the real fixture workers: one whole cast is driven through the
/// public screen — the four fixed rows by manual role/picker picks, one character by selecting its
/// role row and then a pick, and the rest by a single automatic fill under the broadened accent
/// filter — and the workflow's own cast state and readiness are then asserted, so the proof never
/// rests on the screen's mirror of the product state.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class CastingSeamTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");
    private static readonly VoiceReference Natasha = new("edge", "en-AU-NatashaNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference FemaleFallback = new("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback = new("phonon", ScriptedProviderDescriptions.MaleFallbackVoice);

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "seam.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers);
        return workflow;
    }

    private static CastingViewModel NewCasting(BookWorkflow workflow, TtsProviderRegistry providers) =>
        new(workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

    private static void MarshalInline(Action action) => action();

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static CastRole FixedRole(CastSnapshot cast, CastRoleKind kind) =>
        cast.Roles.Single(role => role.Kind == kind);

    private static CastRole CharacterRole(CastSnapshot cast, string characterId) =>
        cast.Roles.Single(role => role.CharacterId == characterId);

    private static CastAssignment AssignmentOf(CastSnapshot cast, CastRole role) =>
        cast.StateOf(role)?.Assignment
        ?? throw new InvalidOperationException($"{role.DisplayName} holds no voice.");

    private static void AssertManual(CastSnapshot cast, CastRole role, VoiceReference voice) =>
        Assert.Equal(new CastAssignment(voice, VoiceProvenance.Manual), cast.StateOf(role)?.Assignment);

    [Fact]
    public async Task The_whole_cast_is_driven_through_the_picker_and_one_automatic_fill_reads_ready()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-seam");
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        // The broadened filter is what offers the off-US/UK voices this cast still needs; the
        // automatic pass reads the same selection the filter publishes.
        casting.IsOtherAccentsEnabled = true;

        // The four fixed rows through the role/picker pair. The fallback rows take their own
        // gendered offline voice, and the narrator and unknown speaker take the two Edge voices
        // that leave both character pools intact.
        casting.SelectedRoleRow = casting.RoleRows[0];
        casting.SelectedRow = Row(casting, Aria.VoiceId);
        casting.SelectedRoleRow = casting.RoleRows[1];
        casting.SelectedRow = Row(casting, FemaleFallback.VoiceId);
        casting.SelectedRoleRow = casting.RoleRows[2];
        casting.SelectedRow = Row(casting, MaleFallback.VoiceId);
        casting.SelectedRoleRow = casting.RoleRows[3];
        casting.SelectedRow = Row(casting, NoGender.VoiceId);

        // Exactly one character through the role list: selecting that character's row retargets
        // the picker, and the following pick is what lands the voice.
        casting.SelectedRoleRow = casting.RoleRows.Single(row => row.Role.CharacterId == "15");
        Assert.Equal("15", casting.SelectedRoleRow?.Role.CharacterId);
        Row(casting, Katja.VoiceId).SelectCommand.Execute(null);

        CastSnapshot afterCharacter = workflow.ReadSnapshot().Cast;
        AssertManual(afterCharacter, CharacterRole(afterCharacter, "15"), Katja);

        // Anna's pool otherwise holds the deprecated UK voice as its only non-manual female voice,
        // which would leave the cast unready after the pass. Pinning her available voice keeps the
        // one automatic fill below about the role that can only take one voice.
        casting.SelectedRoleRow = casting.RoleRows.Single(row => row.DisplayName == "Anna");
        casting.SelectedRow = Row(casting, Natasha.VoiceId);
        CastSnapshot afterAnna = workflow.ReadSnapshot().Cast;
        AssertManual(afterAnna, afterAnna.Roles.Single(role => role.DisplayName == "Anna"), Natasha);

        // Exactly one randomize press, over the roles still without a manual voice.
        casting.RandomizeCommand.Execute(null);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(7, cast.Roles.Count);
        Assert.All(cast.Roles, role => Assert.NotNull(cast.StateOf(role)?.Assignment));

        AssertManual(cast, FixedRole(cast, CastRoleKind.Narrator), Aria);
        AssertManual(cast, FixedRole(cast, CastRoleKind.FallbackFemale), FemaleFallback);
        AssertManual(cast, FixedRole(cast, CastRoleKind.FallbackMale), MaleFallback);
        AssertManual(cast, FixedRole(cast, CastRoleKind.UnknownSpeaker), NoGender);
        AssertManual(cast, CharacterRole(cast, "15"), Katja);

        // The one character the pass filled: Tom's only male voice, which no manual pick holds.
        VoiceReference[] manualVoices = [Aria, FemaleFallback, MaleFallback, NoGender, Katja, Natasha];
        CastRole tom = cast.Roles.Single(role => role.DisplayName == "Tom");
        CastAssignment automatic = AssignmentOf(cast, tom);
        Assert.Equal(VoiceProvenance.Automatic, automatic.Provenance);
        Assert.DoesNotContain(automatic.Voice, manualVoices);

        Assert.True(casting.IsReady, string.Join(" | ", workflow.ReadSnapshot().Cast.RoleStates.Select(
            state => $"{state.Role.DisplayName}={state.Assignment?.Voice.VoiceId ?? "none"}:{state.Problem ?? "-"}")));
        Assert.Equal("The cast is ready.", casting.ReadinessText);
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
    }

    [Fact]
    public void The_randomize_gate_names_every_missing_static_row_and_disables_the_press()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-randomize-noop");
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);

        Assert.False(casting.RandomizeCommand.CanExecute(null));
        Assert.Equal("", casting.RandomizeCountText);
        Assert.Contains("Narrator", casting.RandomizeBlockedText, StringComparison.Ordinal);
        Assert.Contains("Fallback female", casting.RandomizeBlockedText, StringComparison.Ordinal);
        Assert.Contains("Fallback male", casting.RandomizeBlockedText, StringComparison.Ordinal);
        Assert.Contains("Unknown speaker", casting.RandomizeBlockedText, StringComparison.Ordinal);
        Assert.Equal(0, workflow.ReadSnapshot().Cast.Round);
    }

    [Fact]
    public async Task Every_assigned_row_says_auto_or_yours()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-provenance");
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        Assert.All(casting.RoleRows, row => Assert.Equal("", row.ProvenanceText));

        // The four static rows are chosen by hand; the pass fills the characters only.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator), Aria, CastingChoices.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackFemale), FemaleFallback, CastingChoices.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.FallbackMale), MaleFallback, CastingChoices.None);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.UnknownSpeaker), NoGender, CastingChoices.None);
        casting.RefreshRoles();

        casting.RandomizeCommand.Execute(null);

        Assert.All(
            casting.RoleRows.Where(row => row.Role.Kind == CastRoleKind.Character),
            row => Assert.Equal("auto", row.ProvenanceText));
        Assert.All(
            casting.RoleRows.Where(row => row.Role.Kind != CastRoleKind.Character),
            row => Assert.Equal("yours", row.ProvenanceText));

        casting.SelectedRoleRow = casting.RoleRows[0];
        casting.SelectedRow = Row(casting, Aria.VoiceId);

        Assert.Equal("yours", casting.RoleRows[0].ProvenanceText);
    }
}
