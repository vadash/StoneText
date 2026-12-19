using StoneText.App.Analysis;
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
/// The accessible names of the casting screen: a role row names its assignment and how that
/// assignment came to be, a character row also names the preference and its evidence, and a
/// picker row names the role that holds its voice. Play carries its own name, and each name
/// changes only when the facts it states change, so a held state is never visual-only.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class AccessibleNameTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "cast.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers);
        return workflow;
    }

    private static TtsProviderRegistry EdgeRegistry() =>
        ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));

    private static (BookWorkflow Workflow, CastingViewModel Casting) NewScreen(string name)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(name);
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, EdgeRegistry());
        var casting = TestViewModels.Casting(workflow, EdgeRegistry(), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        return (workflow, casting);
    }

    private static CastRoleRowViewModel RoleRow(CastingViewModel casting, CastRoleKind kind, string? characterId = null) =>
        casting.RoleRows.Single(row => row.Kind == kind && row.Role.CharacterId == characterId);

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static void MarshalInline(Action action) => action();

    [Fact]
    public async Task A_role_row_name_reads_not_chosen_then_the_voice_and_its_provenance()
    {
        (_, CastingViewModel casting) = NewScreen("accessible-role-name");
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastRoleRowViewModel narrator = RoleRow(casting, CastRoleKind.Narrator);
        Assert.Equal("Narrator, not chosen", narrator.AccessibleName);

        casting.SelectedRoleRow = narrator;
        casting.SelectedRow = Row(casting, Aria.VoiceId);

        Assert.Equal("Narrator, [F] Edge-Aria, yours", narrator.AccessibleName);
    }

    [Fact]
    public async Task A_character_row_name_carries_the_preference_source_and_its_owner()
    {
        (_, CastingViewModel casting) = NewScreen("accessible-character-name");
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastRoleRowViewModel tom = RoleRow(casting, CastRoleKind.Character, "3");
        Assert.Equal("Tom, not chosen, Male · from pronouns", tom.AccessibleName);

        tom.Preference = CastingPreference.Female;

        Assert.Equal("Tom, not chosen, Female · yours", tom.AccessibleName);
    }

    [Fact]
    public async Task A_picker_row_names_the_role_that_holds_its_voice()
    {
        (_, CastingViewModel casting) = NewScreen("accessible-held-name");
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.FallbackFemale);
        casting.SelectedRow = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.Character, "3");

        CastingRowViewModel held = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        // The reserved voice keeps its row, previews, and carries the reservation reason; only
        // the take is refused.
        Assert.Contains(held, casting.Rows);
        Assert.Equal(VoiceMarkKind.Reserved, held.MarkKind);
        Assert.Equal("in use", held.MarkText);
        Assert.Equal("Fallback female", held.HolderText);
        Assert.True(held.IsReserved);
        Assert.True(held.IsStruck);
        Assert.False(held.IsSelectable);
        Assert.Contains("reserved for the Fallback female role", held.AccessibleName, StringComparison.Ordinal);

        CastingRowViewModel unheld = Row(casting, Aria.VoiceId);
        Assert.Equal("", unheld.HolderText);
        Assert.DoesNotContain("reserved for", unheld.AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_play_name_follows_the_play_label()
    {
        (_, CastingViewModel casting) = NewScreen("accessible-play-name");
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastingRowViewModel row = Row(casting, Aria.VoiceId);

        Assert.Equal($"Play {row.DisplayName}", row.PlayAccessibleName);

        row.IsPreparing = true;
        Assert.Equal($"Preparing {row.DisplayName}", row.PlayAccessibleName);

        row.IsPreparing = false;
        row.IsPlaying = true;
        Assert.Equal($"Stop {row.DisplayName}", row.PlayAccessibleName);

        row.IsPlaying = false;
        Assert.Equal($"Play {row.DisplayName}", row.PlayAccessibleName);
    }

    [Fact]
    public async Task The_role_name_raises_once_per_change_and_never_for_a_no_op()
    {
        (BookWorkflow workflow, CastingViewModel casting) = NewScreen("accessible-name-events");
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastRoleRowViewModel narrator = RoleRow(casting, CastRoleKind.Narrator);
        List<string?> raised = [];
        narrator.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        casting.SelectedRoleRow = narrator;

        casting.SelectedRow = Row(casting, Aria.VoiceId);

        Assert.Single(raised, nameof(CastRoleRowViewModel.AccessibleName));

        raised.Clear();
        CastAssignment? assignment = workflow.ReadSnapshot().Cast.StateOf(narrator.Role)?.Assignment;
        narrator.Sync(
            assignment,
            workflow.ReadSnapshot().Catalog?.Records.FirstOrDefault(record => record.Reference == assignment?.Voice),
            narrator.ProblemText);

        Assert.DoesNotContain(nameof(CastRoleRowViewModel.AccessibleName), raised);
    }
}
