using StoneText.App.Speech;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Carry-over screen adapter at its public seam: one book snapshot in, read-only display rows
/// out. The layer owns ordering, visibility, state, and counts; these tests keep only the adapter's
/// text, voice display, automation identities, and Drop/Restore mapping.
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

        CarryOverScreen screen = CarryOverScreen.From(Book(Layer(rows), states, Catalog));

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
        Assert.Equal("—", byRole["conflict-role"].VoiceText);
        Assert.Equal("Edge-Lena", byRole["kept-role"].VoiceText);
        Assert.Equal("CarryOverRowDrop:kept-role", byRole["kept-role"].DropAutomationId);
        Assert.Equal("CarryOverRowRestore:user-dropped-role", byRole["user-dropped-role"].RestoreAutomationId);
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
            CarriedCast: layer);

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
