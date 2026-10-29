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
/// public screen — the four fixed rows by manual role/picker picks, one character through the
/// assignment modal and a following pick, and the rest by a single automatic fill under the
/// broadened accent filter — and the workflow's own cast state and readiness are then asserted, so
/// the proof never rests on the screen's mirror of the product state.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastingSeamTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference FemaleFallback = new("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback = new("phonon", ScriptedProviderDescriptions.MaleFallbackVoice);

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (job, cancellation, progress) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            providers);
        workflow.Import(AnalysisFixtures.MergeEpub(caseDirectory, "seam.epub"));
        workflow.Analyze();
        return workflow;
    }

    private static CastingViewModel NewCasting(BookWorkflow workflow, TtsProviderRegistry providers) =>
        new(workflow, providers, MarshalInline, new ScriptedPreviewPlayer());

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

        // Exactly one character through the modal: the modal row retargets the picker to that
        // character and closes, and the following pick is what lands the voice.
        CastingModalRowViewModel modalRow = casting.ModalRows.Single(row => row.CharacterId == "15");
        casting.OpenAssignmentCommand.Execute(null);
        Assert.True(casting.IsAssignmentModalOpen);
        modalRow.AssignCommand.Execute(null);
        Assert.False(casting.IsAssignmentModalOpen);
        Assert.Equal("15", casting.SelectedRoleRow?.Role.CharacterId);
        Row(casting, Katja.VoiceId).SelectCommand.Execute(null);

        CastSnapshot afterModal = workflow.ReadSnapshot().Cast;
        AssertManual(afterModal, CharacterRole(afterModal, "15"), Katja);

        // Exactly one automatic fill, over the characters still without a manual voice.
        casting.AutoCastCommand.Execute(null);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(7, cast.Roles.Count);
        Assert.All(cast.Roles, role => Assert.NotNull(cast.StateOf(role)?.Assignment));

        AssertManual(cast, FixedRole(cast, CastRoleKind.Narrator), Aria);
        AssertManual(cast, FixedRole(cast, CastRoleKind.FallbackFemale), FemaleFallback);
        AssertManual(cast, FixedRole(cast, CastRoleKind.FallbackMale), MaleFallback);
        AssertManual(cast, FixedRole(cast, CastRoleKind.UnknownSpeaker), NoGender);
        AssertManual(cast, CharacterRole(cast, "15"), Katja);

        // The two characters the pass filled: distinct automatic voices that are none of the
        // manual picks. That list carries the two reserved fallback voices too, so a pass can
        // never have taken one of its own reservations.
        VoiceReference[] manualVoices = [Aria, FemaleFallback, MaleFallback, NoGender, Katja];
        CastAssignment[] automatic = [.. cast.Roles
            .Where(role => role.Kind == CastRoleKind.Character && role.CharacterId != "15")
            .Select(role => AssignmentOf(cast, role))];
        Assert.Equal(2, automatic.Length);
        Assert.All(automatic, assignment => Assert.Equal(VoiceProvenance.Automatic, assignment.Provenance));
        Assert.Equal(automatic.Length, automatic.Select(assignment => assignment.Voice).Distinct().Count());
        Assert.All(automatic, assignment => Assert.DoesNotContain(assignment.Voice, manualVoices));

        Assert.True(casting.IsReady);
        Assert.Equal("The cast is ready.", casting.ReadinessText);
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
    }
}
