using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The refusal half of the role picker: a fallback reservation and a fallback row's voice rule
/// disable the row from the shared assignability answer, and a refusal that still happens — the
/// workflow moved under the built rows — reports the guard's reason instead of silently reverting.
/// </summary>
public sealed partial class CastRolePickerTests
{
    [Fact]
    public async Task A_fallback_held_voice_keeps_its_row_and_is_refused()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-fallback-held");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastRoleRowViewModel fallback = RoleRow(casting, CastRoleKind.FallbackFemale);
        casting.SelectedRoleRow = fallback;
        casting.SelectedRow = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.Equal(
            new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice),
            workflow.ReadSnapshot().Cast.StateOf(fallback.Role)?.Assignment!.Voice);

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.Character, "3");
        CastingRowViewModel reserved = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.Equal(VoiceMarkKind.Reserved, reserved.MarkKind);
        Assert.True(reserved.IsStruck);
        Assert.Equal("in use", reserved.MarkText);
        Assert.Contains(
            $"The voice phonon/{ScriptedProviderDescriptions.FemaleFallbackVoice} is reserved for the Fallback female role.",
            reserved.RefusalReason,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Edge fallback", reserved.RefusalReason, StringComparison.Ordinal);
        Assert.False(reserved.IsSelectable);
        Assert.False(reserved.SelectCommand.CanExecute(null));

        casting.SelectedRow = reserved;

        // The reservation refuses the take and says why: the reason reaches the picker, the
        // character stays empty, the fallback row keeps its voice, and the selection falls back
        // to the character's own (absent) choice.
        Assert.Contains(
            $"The voice phonon/{ScriptedProviderDescriptions.FemaleFallbackVoice} is reserved for the Fallback female role.",
            casting.AssignmentProblemText,
            StringComparison.Ordinal);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.Character, "3").Role)?.Assignment);
        Assert.Equal(
            new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice),
            workflow.ReadSnapshot().Cast.StateOf(fallback.Role)?.Assignment!.Voice);
        Assert.NotSame(reserved, casting.SelectedRow);
    }

    [Fact]
    public async Task A_fallback_column_offers_only_the_matching_gender_offline_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-fallback-column");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        casting.SelectedRoleRow = RoleRow(casting, CastRoleKind.FallbackFemale);

        // The shared answer refuses every voice the fallback row cannot hold, so the row is
        // disabled instead of clickable-then-reverted.
        CastingRowViewModel edge = Row(casting, "en-US-AriaNeural");
        Assert.False(edge.IsSelectable);
        Assert.False(edge.SelectCommand.CanExecute(null));
        CastingRowViewModel wrongGender = Row(casting, ScriptedProviderDescriptions.MaleFallbackVoice);
        Assert.False(wrongGender.IsSelectable);
        Assert.False(wrongGender.SelectCommand.CanExecute(null));
        CastingRowViewModel matched = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.True(matched.IsSelectable);
        Assert.True(matched.SelectCommand.CanExecute(null));

        casting.SelectedRow = matched;

        Assert.Equal(
            new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice),
            workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.FallbackFemale).Role)?.Assignment!.Voice);
        Assert.Same(matched, casting.SelectedRow);
        Assert.Equal("", casting.AssignmentProblemText);
    }

    [Fact]
    public async Task A_stale_row_blocked_by_a_newer_reservation_reports_the_guard_and_restores_the_selection()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-stale-row");
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))));
        var casting = TestViewModels.Casting(workflow, ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"))), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        CastRoleRowViewModel character = RoleRow(casting, CastRoleKind.Character, "3");
        casting.SelectedRoleRow = character;
        CastingRowViewModel stale = Row(casting, ScriptedProviderDescriptions.FemaleFallbackVoice);
        Assert.True(stale.IsSelectable);

        // The workflow moves under the built rows, so the row still looks assignable while the
        // guard already refuses it.
        workflow.AssignVoice(RoleRow(casting, CastRoleKind.FallbackFemale).Role, new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice), CastingChoices.None);

        casting.SelectedRow = stale;

        // The take is refused with the shared reason exactly: the stale row reports the sentence a
        // rebuilt row would, never the guard exception's parameter-name suffix.
        Assert.Equal(
            $"The voice phonon/{ScriptedProviderDescriptions.FemaleFallbackVoice} is reserved for the Fallback female role.",
            casting.AssignmentProblemText);
        Assert.Null(workflow.ReadSnapshot().Cast.StateOf(character.Role)?.Assignment);
        Assert.Equal(
            new VoiceReference("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice),
            workflow.ReadSnapshot().Cast.StateOf(RoleRow(casting, CastRoleKind.FallbackFemale).Role)?.Assignment!.Voice);
        Assert.Null(casting.SelectedRow);
    }
}
