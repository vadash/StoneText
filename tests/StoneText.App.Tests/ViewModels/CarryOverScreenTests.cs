using StoneText.App.Speech;
using StoneText.App.ViewModels;
using StoneText.App.VoiceFix;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Carry-over screen projection at its public seam: one book snapshot in, the read-only rows
/// and their counts out. The tests build the snapshot directly because the projection's whole
/// contract is which facts of the applied layer and the cast it reads, never how they were
/// produced.
/// </summary>
public sealed class CarryOverScreenTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");
    private static readonly VoiceReference Mira = new("edge", "en-US-MiraNeural");

    private static readonly TtsCatalogResult Catalog = new(
        [Record(Lena, "Lena"), Record(Mira, "Mira")],
        "revision",
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void Rows_order_by_stakes_then_ambiguity_then_band_then_names()
    {
        CarriedCastRow[] rows =
        [
            Row("low", passages: 2, previousPassages: 1, voice: Lena),
            Row("band-weak", passages: 4, previousPassages: 3, band: CarryOverBand.Partial, voice: Lena),
            Row("band-strong", passages: 4, previousPassages: 3, voice: Lena),
            Row("ambiguous", passages: 3, previousPassages: 2, band: CarryOverBand.Alias, ambiguous: true, voice: Lena),
            Row("plain", passages: 3, previousPassages: 2, band: CarryOverBand.Alias, voice: Lena),
            Row("name-a", passages: 5, previousPassages: 3, band: CarryOverBand.Alias, displayName: "Amy", voice: Lena),
            Row("name-z", passages: 5, previousPassages: 3, band: CarryOverBand.Alias, displayName: "Zed", voice: Lena),
            Row("top", passages: 9, previousPassages: 4, band: CarryOverBand.Partial, voice: Lena),
        ];

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(rows)));

        string[] expected =
        [
            "top", "name-a", "name-z", "band-strong", "band-weak", "ambiguous", "plain", "low",
        ];
        Assert.Equal(expected, screen.Rows.Select(row => row.RoleKey).ToArray());
        Assert.True(screen.Rows.Single(row => row.RoleKey == "ambiguous").Ambiguous);
    }

    [Fact]
    public void A_row_names_both_books_with_their_passage_counts()
    {
        CarriedCastRow row = Row(
            "mirian",
            passages: 30,
            previousPassages: 41,
            displayName: "Mirian",
            previousDisplayName: "Mirian",
            voice: Lena);

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(row)));

        CarryOverRow projected = Assert.Single(screen.Rows);
        Assert.Equal("Mirian · 30", projected.ThisBookText);
        Assert.Equal("Mirian · 41", projected.PreviousBookText);
    }

    [Fact]
    public void An_automatic_row_hides_at_two_stakes_and_lists_at_three()
    {
        CarriedCastRow hidden = Row("minor", passages: 1, previousPassages: 1, voice: Lena);
        CarryOverScreen hiddenScreen = CarryOverScreen.From(Book(Layer(hidden)));

        Assert.Empty(hiddenScreen.Rows);
        Assert.Equal(1, hiddenScreen.Minor);

        CarriedCastRow listed = hidden with { PassageCount = 2 };
        CarryOverScreen listedScreen = CarryOverScreen.From(Book(
            Layer(listed),
            [State("minor", new CastAssignment(Lena, VoiceProvenance.Automatic))]));

        Assert.Single(listedScreen.Rows);
        Assert.Equal(0, listedScreen.Minor);
        Assert.Equal(1, listedScreen.Kept);
    }

    [Fact]
    public void A_manual_row_lists_however_small_its_stakes()
    {
        CarriedCastRow row = Row("manual", passages: 1, previousPassages: 0, voice: Lena, provenance: VoiceProvenance.Manual);

        CarryOverScreen screen = CarryOverScreen.From(Book(
            Layer(row),
            [State("manual", new CastAssignment(Lena, VoiceProvenance.Manual))]));

        CarryOverRow projected = Assert.Single(screen.Rows);
        Assert.Equal("yours", projected.StateText);
        Assert.Equal(0, screen.Minor);
        Assert.Equal(1, screen.Yours);
    }

    [Fact]
    public void Every_row_state_derives_from_the_cast()
    {
        CarriedCastRow[] rows =
        [
            Row("kept-role", voice: Lena),
            Row("moved-role", voice: Lena),
            Row("yours-role", voice: Lena, provenance: VoiceProvenance.Manual),
            Row("unassigned-role", voice: Lena),
            Row("absent-role", voice: Lena),
            Row("conflict-role", voice: Lena, dropReason: "The voice is held by another role."),
        ];
        CastRoleState[] states =
        [
            State("kept-role", new CastAssignment(Lena, VoiceProvenance.Automatic)),
            State("moved-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
            State("yours-role", new CastAssignment(Lena, VoiceProvenance.Manual)),
            State("unassigned-role", null),
            State("conflict-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
        ];

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(rows), states, Catalog));

        Dictionary<string, CarryOverRow> byRole = screen.Rows.ToDictionary(row => row.RoleKey);
        Assert.Equal("kept", byRole["kept-role"].StateText);
        Assert.Equal("moved", byRole["moved-role"].StateText);
        Assert.Equal("yours", byRole["yours-role"].StateText);
        Assert.Equal("dropped", byRole["unassigned-role"].StateText);
        Assert.Equal("dropped", byRole["absent-role"].StateText);
        Assert.Equal("dropped", byRole["conflict-role"].StateText);
        Assert.Equal("—", byRole["conflict-role"].VoiceText);
        Assert.Equal("Edge-Lena", byRole["kept-role"].VoiceText);
        Assert.Equal((1, 1, 1, 3), (screen.Kept, screen.Moved, screen.Yours, screen.Dropped));
    }

    [Fact]
    public void A_row_whose_previous_book_held_no_voice_is_counted_and_not_listed()
    {
        CarriedCastRow row = Row("voiceless", passages: 4, previousPassages: 4, voice: null, provenance: null);

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(row)));

        Assert.Empty(screen.Rows);
        Assert.Equal(1, screen.MatchedWithoutVoice);
    }

    [Fact]
    public void Summary_counts_each_listed_row_once_and_names_the_shift()
    {
        CarriedCastRow[] rows =
        [
            Row("kept-role", voice: Lena),
            Row("moved-role", voice: Lena),
            Row("yours-role", voice: Lena, provenance: VoiceProvenance.Manual),
            Row("dropped-role", voice: Lena),
            Row("minor-role", passages: 1, previousPassages: 1, voice: Lena),
            Row("voiceless", voice: null, provenance: null),
        ];
        CastRoleState[] states =
        [
            State("kept-role", new CastAssignment(Lena, VoiceProvenance.Automatic)),
            State("moved-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
            State("yours-role", new CastAssignment(Lena, VoiceProvenance.Manual)),
            State("dropped-role", null),
        ];

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(rows), states));

        Assert.Equal(4, screen.Rows.Count);
        Assert.Equal("1 kept · 1 moved · 1 dropped · 1 yours · 1 minor · 1 matched without a voice", screen.SummaryText);
    }

    [Fact]
    public void A_book_without_a_carried_layer_has_no_rows_and_an_all_zero_summary()
    {
        CarryOverScreen screen = CarryOverScreen.From(Book(layer: null));

        Assert.True(screen.IsEmpty);
        Assert.Equal("0 kept · 0 moved · 0 dropped · 0 yours · 0 minor · 0 matched without a voice", screen.SummaryText);
    }

    [Fact]
    public void Match_text_names_every_band_in_lowercase()
    {
        CarriedCastRow[] rows =
        [
            Row("exact", band: CarryOverBand.Exact, voice: Lena),
            Row("alias", band: CarryOverBand.Alias, voice: Lena),
            Row("partial", band: CarryOverBand.Partial, voice: Lena),
            Row("none", band: CarryOverBand.None, voice: Lena),
        ];

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(rows)));

        Dictionary<string, string> byRole = screen.Rows.ToDictionary(row => row.RoleKey, row => row.MatchText);
        Assert.Equal("exact", byRole["exact"]);
        Assert.Equal("alias", byRole["alias"]);
        Assert.Equal("partial", byRole["partial"]);
        Assert.Equal("none", byRole["none"]);
    }

    [Fact]
    public void Each_row_carries_the_automation_id_of_its_own_role()
    {
        CarriedCastRow[] rows = [Row("mirian", voice: Lena), Row("tomas", voice: Lena)];

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(rows)));

        string[] expected = ["CarryOverRow:mirian", "CarryOverRow:tomas"];
        Assert.Equal(expected, screen.Rows.Select(row => row.RowAutomationId).ToArray());
    }

    [Fact]
    public void Drop_and_restore_follow_the_row_state()
    {
        CarriedCastRow[] rows =
        [
            Row("kept-role", voice: Lena),
            Row("moved-role", voice: Lena),
            Row("yours-role", voice: Lena, provenance: VoiceProvenance.Manual),
            Row("user-dropped-role", voice: Lena, userDropped: true),
            Row("conflict-role", voice: Lena, dropReason: "The voice is held by another role."),
        ];
        CastRoleState[] states =
        [
            State("kept-role", new CastAssignment(Lena, VoiceProvenance.Automatic)),
            State("moved-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
            State("yours-role", new CastAssignment(Lena, VoiceProvenance.Manual)),
            State("user-dropped-role", new CastAssignment(Lena, VoiceProvenance.Automatic)),
            State("conflict-role", new CastAssignment(Mira, VoiceProvenance.Automatic)),
        ];

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(rows), states));

        Dictionary<string, CarryOverRow> byRole = screen.Rows.ToDictionary(row => row.RoleKey);
        Assert.True(byRole["kept-role"].CanDrop);
        Assert.True(byRole["moved-role"].CanDrop);
        Assert.True(byRole["yours-role"].CanDrop);
        Assert.False(byRole["kept-role"].CanRestore);
        Assert.True(byRole["user-dropped-role"].CanRestore);
        Assert.False(byRole["user-dropped-role"].CanDrop);
        Assert.Equal("dropped", byRole["user-dropped-role"].StateText);
        Assert.False(byRole["conflict-role"].CanDrop);
        Assert.False(byRole["conflict-role"].CanRestore);
        Assert.Equal("CarryOverRowDrop:kept-role", byRole["kept-role"].DropAutomationId);
        Assert.Equal("CarryOverRowRestore:user-dropped-role", byRole["user-dropped-role"].RestoreAutomationId);
    }

    [Fact]
    public void A_user_dropped_automatic_row_stays_listed_at_two_stakes()
    {
        CarriedCastRow row = Row("minor", passages: 1, previousPassages: 1, voice: Lena, userDropped: true);

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(row)));

        CarryOverRow projected = Assert.Single(screen.Rows);
        Assert.Equal("dropped", projected.StateText);
        Assert.True(projected.CanRestore);
        Assert.Equal(0, screen.Minor);
        Assert.Equal(1, screen.Dropped);
    }

    private static BookSnapshot Book(
        CarriedCastLayer? layer,
        IReadOnlyList<CastRoleState>? roleStates = null,
        TtsCatalogResult? catalog = null) =>
        new(
            Import: null,
            Analysis: null,
            Catalog: catalog,
            Cast: new CastSnapshot(
                [],
                roleStates ?? [],
                new CastReadiness(Complete: true, Problems: []),
                0,
                catalog,
                new AccentSelection(Us: true, Uk: true, Other: false)),
            Conversion: new ConversionStatus(
                ConversionPhase.Idle,
                Stage: null,
                0,
                0,
                0,
                0,
                SynthesisGroupWidths.None,
                Failure: null,
                0,
                []),
            ConversionCheckpointed: false,
            ConversionInFlight: false,
            Unfinished: null,
            AnalysisAttempted: false,
            AnalysisInFlight: false,
            CarryOver: null,
            CarriedCast: layer,
            VoiceFix: VoiceFixStage.NotRun(settled: true));

    private static CarriedCastLayer Layer(params CarriedCastRow[] rows) => new("previous.json", rows);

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

    private static VoiceCatalogRecord Record(VoiceReference voice, string displayName) =>
        new(
            voice,
            BuiltIn: true,
            displayName,
            Description: null,
            VoiceGender.Unknown,
            VoiceAccent.Us,
            SourceRevision: null,
            Available: true,
            ProblemReason: null);
}
