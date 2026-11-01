using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The pure carry-over rule a successful analysis applies to the cast: the cast the previous
/// analysis planned belongs to the old character list, so every automatic choice is dropped, and
/// a manual choice survives only while its role survives. The public workflow cannot reach this
/// state, because one conversion admits one analysis attempt and a randomize pass needs the
/// analysis it would clear, so the rule is proved directly.
/// </summary>
public sealed class CastResetTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference FemaleFallback = new("wav", "female-fallback");
    private static readonly VoiceReference MaleFallback = new("wav", "male-fallback");

    private static readonly CastRole Narrator = new(CastRoleKind.Narrator, null, "Narrator", 0, null);
    private static readonly CastRole Unknown = new(CastRoleKind.UnknownSpeaker, null, "Unknown speaker", 0, null);
    private static readonly CastRole FallbackFemaleRow = new(CastRoleKind.FallbackFemale, null, "Fallback female", 0, null);
    private static readonly CastRole FallbackMaleRow = new(CastRoleKind.FallbackMale, null, "Fallback male", 0, null);
    private static readonly CastRole Ken = new(CastRoleKind.Character, "ken", "Ken", 4, null);

    private static Dictionary<string, CastAssignment> Assignments(
        params (CastRole Role, VoiceReference Voice, VoiceProvenance Provenance)[] rows) =>
        rows.ToDictionary(
            row => row.Role.RoleKey,
            row => new CastAssignment(row.Voice, row.Provenance),
            StringComparer.Ordinal);

    [Fact]
    public void An_automatic_character_assignment_is_dropped()
    {
        Dictionary<string, CastAssignment> before = Assignments((Ken, Aria, VoiceProvenance.Automatic));

        IReadOnlyDictionary<string, CastAssignment> after =
            CastReset.AfterAnalysis(before, [Narrator, Unknown, FallbackFemaleRow, FallbackMaleRow, Ken]);

        Assert.Empty(after);
        Assert.Single(before);
    }

    [Fact]
    public void A_manual_character_assignment_survives_while_its_role_survives()
    {
        Dictionary<string, CastAssignment> before = Assignments((Ken, Aria, VoiceProvenance.Manual));

        IReadOnlyDictionary<string, CastAssignment> after =
            CastReset.AfterAnalysis(before, [Narrator, Unknown, FallbackFemaleRow, FallbackMaleRow, Ken]);

        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), after["ken"]);
    }

    [Fact]
    public void A_manual_assignment_for_a_vanished_character_is_dropped()
    {
        CastRole gone = new(CastRoleKind.Character, "gone", "Gone", 1, null);
        Dictionary<string, CastAssignment> before = Assignments((gone, Aria, VoiceProvenance.Manual));

        IReadOnlyDictionary<string, CastAssignment> after =
            CastReset.AfterAnalysis(before, [Narrator, Unknown, FallbackFemaleRow, FallbackMaleRow, Ken]);

        Assert.Empty(after);
    }

    [Fact]
    public void Manual_narrator_unknown_and_fallback_assignments_survive()
    {
        Dictionary<string, CastAssignment> before = Assignments(
            (Narrator, Aria, VoiceProvenance.Manual),
            (Unknown, Ryan, VoiceProvenance.Manual),
            (FallbackFemaleRow, FemaleFallback, VoiceProvenance.Manual),
            (FallbackMaleRow, MaleFallback, VoiceProvenance.Manual));

        IReadOnlyDictionary<string, CastAssignment> after =
            CastReset.AfterAnalysis(before, [Narrator, Unknown, FallbackFemaleRow, FallbackMaleRow]);

        Assert.Equal(4, after.Count);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), after["narrator"]);
        Assert.Equal(new CastAssignment(Ryan, VoiceProvenance.Manual), after["unknown-speaker"]);
        Assert.Equal(new CastAssignment(FemaleFallback, VoiceProvenance.Manual), after["fallback-female"]);
        Assert.Equal(new CastAssignment(MaleFallback, VoiceProvenance.Manual), after["fallback-male"]);
    }
}
