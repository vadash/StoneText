using StoneText.App.Speech;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

public sealed class CarryOverScreenTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");
    private static readonly VoiceReference Mira = new("edge", "en-US-MiraNeural");

    private static readonly TtsCatalogResult Catalog = new(
        [Record(Lena, "Lena"), Record(Mira, "Mira")],
        "revision",
        DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_book_without_a_review_has_no_rows_and_an_all_zero_summary()
    {
        CarryOverScreen screen = CarryOverScreen.From(Book(review: null));

        Assert.True(screen.IsEmpty);
        Assert.False(screen.HasCertain);
        Assert.False(screen.HasUncertain);
        Assert.Equal("0 selected · 0 certain · 0 uncertain · 0 minor hidden · not pending", screen.SummaryText);
    }

    [Fact]
    public void Certain_and_uncertain_groups_are_conditional_and_start_with_zero_selection()
    {
        CarryOverReview review = new(
            "previous.json",
            [
                Candidate("certain", "Tom", "Tom", voice: Lena),
                Candidate("alias", "Huck", "Finn", CarryOverBand.Alias, voice: Mira),
                Candidate("unmatched", sourceName: "Drake", importantUnmatched: true),
            ],
            MinorHiddenCount: 1);

        CarryOverScreen screen = CarryOverScreen.From(Book(review));

        Assert.True(screen.HasCertain);
        Assert.True(screen.HasUncertain);
        Assert.Single(screen.CertainRows);
        Assert.Equal(2, screen.UncertainRows.Count);
        Assert.Equal(["certain", "alias", "source:unmatched"], screen.Rows.Select(row => row.RoleKey));
        Assert.Equal(0, screen.Selected);
        Assert.Equal(1, screen.Certain);
        Assert.Equal(2, screen.Uncertain);
        Assert.Equal(1, screen.MinorHidden);
        Assert.True(screen.Pending);
        Assert.All(screen.Rows, row => Assert.False(row.Selected));
        Assert.Equal("0 selected · 1 certain · 2 uncertain · 1 minor hidden · pending", screen.SummaryText);
    }

    [Fact]
    public void A_minor_only_review_hides_both_groups_and_keeps_its_pending_count()
    {
        CarryOverReview review = new(
            "previous.json",
            [Candidate("minor", "Tom", "Tom") with { Eligible = false }],
            MinorHiddenCount: 1);

        CarryOverScreen screen = CarryOverScreen.From(Book(review));

        Assert.True(screen.IsEmpty);
        Assert.False(screen.HasCertain);
        Assert.False(screen.HasUncertain);
        Assert.Equal(1, screen.MinorHidden);
        Assert.True(screen.Pending);
        Assert.Equal("0 selected · 0 certain · 0 uncertain · 1 minor hidden · pending", screen.SummaryText);
    }

    [Fact]
    public void Each_row_shows_names_counts_shared_passages_evidence_conflict_and_voice_without_internal_ids()
    {
        CarryOverReview review = new(
            "previous.json",
            [
                Candidate(
                    "destination-id-2",
                    "Meena",
                    "Meena",
                    passages: 532,
                    sourcePassages: 32,
                    sharedPassages: 32,
                    contaminated: true,
                    conflictReason: "Distinctive aliases also match another character.",
                    voice: Lena),
            ],
            MinorHiddenCount: 0);

        CarryOverRow row = Assert.Single(CarryOverScreen.From(Book(review)).Rows);

        Assert.Equal("Meena · 532", row.ThisBookText);
        Assert.Equal("Meena · 32", row.PreviousBookText);
        Assert.Equal(32, row.SharedPassages);
        Assert.Equal("exact display name", row.MatchText);
        Assert.Equal("Exact display-name match.", row.EvidenceText);
        Assert.Equal("Distinctive aliases also match another character.", row.ConflictText);
        Assert.Equal("Edge-Lena", row.VoiceText);
        Assert.Equal("pending", row.StateText);
        Assert.True(row.CanSelect);
        Assert.True(row.CanToggle);
        Assert.DoesNotContain("destination-id-2", row.ThisBookText + row.PreviousBookText + row.EvidenceText + row.ConflictText);
        Assert.DoesNotContain("source-destination-id-2", row.ThisBookText + row.PreviousBookText + row.EvidenceText + row.ConflictText);
    }

    [Fact]
    public void An_alias_row_with_a_safe_voice_is_selectable_but_not_certain()
    {
        CarryOverReview review = new(
            "previous.json",
            [Candidate("2", "Huck", "Finn", CarryOverBand.Alias, voice: Mira)],
            MinorHiddenCount: 0);

        CarryOverRow row = Assert.Single(CarryOverScreen.From(Book(review)).Rows);

        Assert.False(row.IsCertain);
        Assert.True(row.CanSelect);
        Assert.Equal("distinctive alias", row.MatchText);
        Assert.Equal("Distinctive alias match.", row.EvidenceText);
        Assert.Equal("Edge-Mira", row.VoiceText);
    }

    [Fact]
    public void An_important_unmatched_source_is_an_uncertain_issue_with_no_destination_or_voice()
    {
        CarryOverReview review = new(
            "previous.json",
            [Candidate("source:drake", sourceName: "Drake", sourcePassages: 60, importantUnmatched: true)],
            MinorHiddenCount: 0);

        CarryOverRow row = Assert.Single(CarryOverScreen.From(Book(review)).UncertainRows);

        Assert.Equal("—", row.ThisBookText);
        Assert.Equal("Drake · 60", row.PreviousBookText);
        Assert.Equal(0, row.SharedPassages);
        Assert.Equal("unmatched", row.MatchText);
        Assert.Equal("—", row.VoiceText);
        Assert.False(row.CanSelect);
    }
    [Fact]
    public void Selected_applied_stale_replaced_and_dropped_states_project_to_rows_and_actions()
    {
        CarryOverReview review = new(
            "previous.json",
            [
                Candidate("applied", "Tom", "Tom", selected: true, applied: true),
                Candidate("stale", "Anna", "Anna", selected: true, applied: true, stale: true, conflictReason: "Refresh changed the match."),
                Candidate("replaced", "Bella", "Bella", applied: true, replaced: true, conflictReason: "A manual voice replaced this match."),
                Candidate("dropped", "Cara", "Cara", dropped: true),
            ],
            MinorHiddenCount: 0);

        CarryOverScreen screen = CarryOverScreen.From(Book(review));
        Dictionary<string, CarryOverRow> rows = screen.Rows.ToDictionary(row => row.RoleKey);

        Assert.Equal(2, screen.Selected);
        Assert.Equal("applied", rows["applied"].StateText);
        Assert.True(rows["applied"].CanDrop);
        Assert.False(rows["applied"].CanReconfirm);
        Assert.Equal("stale", rows["stale"].StateText);
        Assert.True(rows["stale"].CanReconfirm);
        Assert.Equal("replaced", rows["replaced"].StateText);
        Assert.False(rows["replaced"].CanDrop);
        Assert.Equal("dropped", rows["dropped"].StateText);
        Assert.False(rows["dropped"].CanSelect);
    }
    [Fact]
    public void A_stale_applied_row_stays_visible_when_refresh_makes_it_minor()
    {
        CarryOverReview review = new(
            "previous.json",
            [Candidate("stale", "Tom", "Tom", selected: true, applied: true, stale: true) with { Eligible = false }],
            MinorHiddenCount: 0);

        CarryOverRow row = Assert.Single(CarryOverScreen.From(Book(review)).UncertainRows);

        Assert.Equal("stale", row.StateText);
        Assert.True(row.CanReconfirm);
    }



    [Fact]
    public void Each_row_keeps_a_stable_automation_identity()
    {
        CarryOverReview review = new(
            "previous.json",
            [Candidate("mirian", "Mirian", "Mirian", voice: Lena)],
            MinorHiddenCount: 0);

        CarryOverRow row = Assert.Single(CarryOverScreen.From(Book(review)).Rows);

        Assert.Equal("CarryOverRow:mirian", row.RowAutomationId);
    }

    private static BookSnapshot Book(CarryOverReview? review) =>
        new(
            Import: null,
            Analysis: null,
            Catalog: Catalog,
            Cast: new CastSnapshot(
                [],
                [],
                new CastReadiness(Complete: true, Problems: []),
                0,
                Catalog,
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
            AnalysisAttempted: review is not null,
            AnalysisInFlight: false,
            CarryOver: review is null ? null : new CarryOverSource("previous.json", [], [], "previous.json"),
            CarriedCast: null,
            CarryOverReview: review);

    private static CarryOverCandidate Candidate(
        string roleKey,
        string? name = null,
        string? sourceName = null,
        CarryOverBand band = CarryOverBand.Exact,
        int passages = 100,
        int sourcePassages = 100,
        int sharedPassages = 100,
        bool contaminated = false,
        string? conflictReason = null,
        VoiceReference? voice = null,
        bool importantUnmatched = false,
        bool selected = false,
        bool applied = false,
        bool stale = false,
        bool dropped = false,
        bool replaced = false) =>
        new(
            CharacterId: importantUnmatched ? "" : roleKey,
            SourceCharacterId: importantUnmatched ? roleKey : $"source-{roleKey}",
            DisplayName: importantUnmatched ? "" : name ?? roleKey,
            SourceDisplayName: sourceName ?? name ?? roleKey,
            PassageCount: importantUnmatched ? 0 : passages,
            SourcePassageCount: sourcePassages,
            SharedPassages: importantUnmatched ? 0 : sharedPassages,
            DestinationRank: importantUnmatched ? 0 : 1,
            SourceRank: 1,
            MatchBand: importantUnmatched ? CarryOverBand.None : band,
            Ambiguous: false,
            Contaminated: contaminated,
            Eligible: !importantUnmatched,
            Voice: importantUnmatched ? null : voice ?? Lena,
            Provenance: importantUnmatched ? null : VoiceProvenance.Manual,
            ConflictReason: conflictReason,
            ImportantUnmatched: importantUnmatched,
            Selected: selected,
            Applied: applied,
            Stale: stale,
            Dropped: dropped,
            Replaced: replaced);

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
