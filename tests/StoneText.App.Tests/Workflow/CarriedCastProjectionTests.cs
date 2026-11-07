using StoneText.App.Speech;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Workflow;

/// <summary>
/// The carried-cast projection at the layer seam: the state each row answers against a cast
/// snapshot, and the ordered visible rows with their counts. The tests build the layer and the
/// cast directly because the projection's whole contract is which carried rows stay visible, in
/// which order, and which state word each one reads — never how the rows were produced.
/// </summary>
public sealed class CarriedCastProjectionTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");
    private static readonly VoiceReference Mira = new("edge", "en-US-MiraNeural");

    [Fact]
    public void A_row_with_a_drop_reason_reads_dropped_without_consulting_the_cast()
    {
        CarriedCastRow row = Row("conflict-role", voice: Lena, dropReason: "The voice is held by another role.");

        Assert.Equal(
            CarryOverRowState.Dropped,
            row.StateOf(Cast([State("conflict-role", new CastAssignment(Lena, VoiceProvenance.Automatic))])));
    }

    [Fact]
    public void A_user_dropped_row_reads_dropped_without_consulting_the_cast()
    {
        CarriedCastRow row = Row("minor", passages: 1, previousPassages: 1, voice: Lena, userDropped: true);

        Assert.Equal(CarryOverRowState.Dropped, row.StateOf(Cast([])));
    }

    [Fact]
    public void Every_row_state_derives_from_the_cast()
    {
        CarriedCastRow kept = Row("kept-role", voice: Lena);
        CarriedCastRow moved = Row("moved-role", voice: Lena);
        CarriedCastRow yours = Row("yours-role", voice: Lena, provenance: VoiceProvenance.Manual);
        CarriedCastRow unassigned = Row("unassigned-role", voice: Lena);
        CarriedCastRow absent = Row("absent-role", voice: Lena);
        CarriedCastRow conflict = Row("conflict-role", voice: Lena, dropReason: "The voice is held by another role.");
        CastSnapshot cast = Cast(
        [
            State("kept-role", new CastAssignment(Lena, VoiceProvenance.Automatic)),
            State("moved-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
            State("yours-role", new CastAssignment(Lena, VoiceProvenance.Manual)),
            State("unassigned-role", null),
            State("conflict-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
        ]);

        Assert.Equal(CarryOverRowState.Kept, kept.StateOf(cast));
        Assert.Equal(CarryOverRowState.Moved, moved.StateOf(cast));
        Assert.Equal(CarryOverRowState.Yours, yours.StateOf(cast));
        Assert.Equal(CarryOverRowState.Dropped, unassigned.StateOf(cast));
        Assert.Equal(CarryOverRowState.Dropped, absent.StateOf(cast));
        Assert.Equal(CarryOverRowState.Dropped, conflict.StateOf(cast));
    }

    [Fact]
    public void Projection_orders_by_stakes_then_ambiguity_then_band_then_names()
    {
        CarriedCastLayer layer = new(
            "previous.json",
            [
                Row("low", passages: 2, previousPassages: 1, voice: Lena),
                Row("band-weak", passages: 4, previousPassages: 3, band: CarryOverBand.Partial, voice: Lena),
                Row("band-strong", passages: 4, previousPassages: 3, voice: Lena),
                Row("ambiguous", passages: 3, previousPassages: 2, band: CarryOverBand.Alias, ambiguous: true, voice: Lena),
                Row("plain", passages: 3, previousPassages: 2, band: CarryOverBand.Alias, voice: Lena),
                Row("name-a", passages: 5, previousPassages: 3, band: CarryOverBand.Alias, displayName: "Amy", voice: Lena),
                Row("name-z", passages: 5, previousPassages: 3, band: CarryOverBand.Alias, displayName: "Zed", voice: Lena),
                Row("top", passages: 9, previousPassages: 4, band: CarryOverBand.Partial, voice: Lena),
            ]);

        CarriedCastProjection projection = layer.Project(Cast([]));

        string[] expected =
        [
            "top", "name-a", "name-z", "band-strong", "band-weak", "ambiguous", "plain", "low",
        ];
        Assert.Equal(expected, projection.Rows.Select(entry => entry.Row.RoleKey).ToArray());
        Assert.True(projection.Rows.Single(entry => entry.Row.RoleKey == "ambiguous").Row.Ambiguous);
    }

    [Fact]
    public void Projection_counts_outcomes_and_hides_minor_and_voiceless_rows()
    {
        CarriedCastLayer layer = new(
            "previous.json",
            [
                Row("kept-role", voice: Lena),
                Row("moved-role", voice: Lena),
                Row("yours-role", voice: Lena, provenance: VoiceProvenance.Manual),
                Row("dropped-role", voice: Lena),
                Row("minor-role", passages: 1, previousPassages: 1, voice: Lena),
                Row("voiceless", voice: null, provenance: null),
            ]);
        CastSnapshot cast = Cast(
        [
            State("kept-role", new CastAssignment(Lena, VoiceProvenance.Automatic)),
            State("moved-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
            State("yours-role", new CastAssignment(Lena, VoiceProvenance.Manual)),
            State("dropped-role", null),
        ]);

        CarriedCastProjection projection = layer.Project(cast);

        Assert.Equal(4, projection.Rows.Count);
        Assert.Equal((1, 1, 1, 1, 1, 1), (projection.Kept, projection.Moved, projection.Dropped, projection.Yours, projection.Minor, projection.MatchedWithoutVoice));
        Dictionary<string, CarryOverRowState> byRole =
            projection.Rows.ToDictionary(entry => entry.Row.RoleKey, entry => entry.State);
        Assert.Equal(CarryOverRowState.Kept, byRole["kept-role"]);
        Assert.Equal(CarryOverRowState.Moved, byRole["moved-role"]);
        Assert.Equal(CarryOverRowState.Yours, byRole["yours-role"]);
        Assert.Equal(CarryOverRowState.Dropped, byRole["dropped-role"]);
    }

    [Fact]
    public void An_automatic_row_hides_at_two_stakes_and_lists_at_three()
    {
        CarriedCastLayer hidden = new("previous.json", [Row("minor", passages: 1, previousPassages: 1, voice: Lena)]);

        CarriedCastProjection hiddenProjection = hidden.Project(Cast([]));

        Assert.Empty(hiddenProjection.Rows);
        Assert.Equal(1, hiddenProjection.Minor);

        CarriedCastLayer listed = new("previous.json", [Row("minor", passages: 2, previousPassages: 1, voice: Lena)]);
        CastSnapshot cast = Cast([State("minor", new CastAssignment(Lena, VoiceProvenance.Automatic))]);

        CarriedCastProjection listedProjection = listed.Project(cast);

        Assert.Single(listedProjection.Rows);
        Assert.Equal(0, listedProjection.Minor);
        Assert.Equal(1, listedProjection.Kept);
    }

    [Fact]
    public void A_manual_row_lists_however_small_its_stakes()
    {
        CarriedCastLayer layer = new(
            "previous.json",
            [Row("manual", passages: 1, previousPassages: 0, voice: Lena, provenance: VoiceProvenance.Manual)]);
        CastSnapshot cast = Cast([State("manual", new CastAssignment(Lena, VoiceProvenance.Manual))]);

        CarriedCastProjection projection = layer.Project(cast);

        CarriedRowProjection entry = Assert.Single(projection.Rows);
        Assert.Equal(CarryOverRowState.Yours, entry.State);
        Assert.Equal(0, projection.Minor);
        Assert.Equal(1, projection.Yours);
    }

    [Fact]
    public void A_user_dropped_automatic_row_stays_listed_at_two_stakes()
    {
        CarriedCastLayer layer = new(
            "previous.json",
            [Row("minor", passages: 1, previousPassages: 1, voice: Lena, userDropped: true)]);

        CarriedCastProjection projection = layer.Project(Cast([]));

        CarriedRowProjection entry = Assert.Single(projection.Rows);
        Assert.Equal(CarryOverRowState.Dropped, entry.State);
        Assert.Equal(0, projection.Minor);
        Assert.Equal(1, projection.Dropped);
    }

    [Fact]
    public void This_and_previous_book_texts_name_each_side_with_its_passage_count()
    {
        CarriedCastRow row = Row(
            "mirian",
            passages: 30,
            previousPassages: 41,
            displayName: "Mirian",
            previousDisplayName: "Mirian",
            voice: Lena);

        Assert.Equal("Mirian · 30", CarriedCastLayer.ThisBookText(row));
        Assert.Equal("Mirian · 41", CarriedCastLayer.PreviousBookText(row));
    }

    private static CastSnapshot Cast(IReadOnlyList<CastRoleState> roleStates) =>
        new(
            [],
            roleStates,
            new CastReadiness(Complete: true, Problems: []),
            0,
            Catalog: null,
            new AccentSelection(Us: true, Uk: true, Other: false));

    private static CarriedCastRow Row(
        string roleKey,
        int passages = 4,
        int previousPassages = 4,
        CarryOverBand band = CarryOverBand.Exact,
        bool ambiguous = false,
        VoiceReference? voice = null,
        VoiceProvenance? provenance = VoiceProvenance.Automatic,
        string? dropReason = null,
        string? displayName = null,
        string? previousDisplayName = null,
        bool userDropped = false) =>
        new(
            RoleKey: roleKey,
            CharacterId: roleKey,
            DisplayName: displayName ?? roleKey,
            PassageCount: passages,
            PreviousCharacterId: $"previous-{roleKey}",
            PreviousDisplayName: previousDisplayName ?? roleKey,
            PreviousPassageCount: previousPassages,
            Band: band,
            Ambiguous: ambiguous,
            Voice: voice,
            Provenance: provenance,
            DropReason: dropReason,
            UserDropped: userDropped);

    private static CastRoleState State(string roleKey, CastAssignment? assignment) =>
        new(
            new CastRole(CastRoleKind.Character, roleKey, roleKey, PassageCount: 0, Preference: null),
            assignment,
            Problem: null);
}
