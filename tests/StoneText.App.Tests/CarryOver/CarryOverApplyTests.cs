using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

public sealed class CarryOverApplyTests
{
    private const string EdgeId = "edge";
    private const string ConversionId = "11711711-1717-1717-1717-171717171717";

    private static readonly VoiceReference Aria = new(EdgeId, "en-US-AriaNeural");
    private static readonly VoiceReference Banned = new(EdgeId, "en-US-BannedNeural");
    private static readonly VoiceReference NarratorVoice = new(EdgeId, "en-US-NarratorNeural");
    private static readonly VoiceReference Mira = new(EdgeId, "en-US-MiraNeural");

    [Fact]
    public void Worked_example_builds_pending_groups_without_changing_any_character_assignment()
    {
        CarriedCharacter[] previous =
        [
            Previous("s1", "Sykora", 1376),
            Previous("s2", "Grant", 1161),
            Previous("s3", "Ajax", 74),
            Previous("s4", "Hyax", 140),
            Previous("s5", "Meena", 32),
            Previous("s6", "Waian", 21, "Wai"),
            Previous("s7", "Garuna", 36, "Garu"),
            Previous("s8", "Lady Frelle", 39),
            Previous("s9", "Vora", 1),
            Previous("s10", "Drake", 60),
        ];
        VoiceReference[] voices = previous.Take(8).Select((_, index) => new VoiceReference(EdgeId, $"voice-{index}")).ToArray();
        CarriedAssignment[] assignments = previous.Take(8)
            .Select((character, index) => Manual(character.CharacterId, voices[index]))
            .ToArray();
        CharacterReview[] characters =
        [
            Character("2", "Sykora", 2099),
            Character("3", "Grant", 1280),
            Character("4", "Ajax", 268),
            Character("5", "Hyax", 111),
            Character("6", "Meena", 532, aliases: ["Vora"]),
            Character("7", "Wai", 128),
            Character("8", "Garu", 82),
            Character("9", "Lady Frelle", 17),
            .. Enumerable.Range(0, 3).Select(index => Character($"mid-{index}", $"Mid {index}", 200 - (index * 10))),
            .. Enumerable.Range(0, 11).Select(index => Character($"low-{index}", $"Low {index}", 31 - index)),
        ];
        string sourcePath = Path.Combine("books", "previous-cast.json");
        CarryOverSource source = new("previous-cast.json", previous, assignments, sourcePath);

        BookWorkflow workflow = Analyze(
            Analysis(characters),
            CastingRegistry(Catalog(voices.Select(voice => Record(voice.VoiceId)).ToArray())),
            source);

        BookSnapshot book = workflow.ReadSnapshot();
        CarryOverReview review = book.CarryOverReview!;
        CarryOverScreen screen = CarryOverScreen.From(book);
        Assert.Null(book.CarriedCast);
        Assert.Equal(sourcePath, review.SourcePath);
        Assert.Equal(0, screen.Selected);
        Assert.Equal(4, screen.Certain);
        Assert.Equal(4, screen.Uncertain);
        Assert.Equal("Meena · 532|Wai · 128|Garu · 82|—", string.Join('|', screen.UncertainRows.Select(row => row.ThisBookText)));
        Assert.Equal(1, screen.MinorHidden);
        Assert.True(screen.Pending);
        Assert.Equal(
            ["Sykora", "Grant", "Ajax", "Hyax"],
            screen.CertainRows.Select(row => row.ThisBookText.Split(" · ")[0]));
        Assert.Equal(3, review.Candidates.Single(row => row.SourceDisplayName == "Meena").DestinationRank);
        Assert.Equal(8, review.Candidates.Single(row => row.SourceDisplayName == "Waian").DestinationRank);
        Assert.Equal(10, review.Candidates.Single(row => row.SourceDisplayName == "Garuna").DestinationRank);
        Assert.Equal(22, review.Candidates.Single(row => row.SourceDisplayName == "Lady Frelle").DestinationRank);
        Assert.True(review.Candidates.Single(row => row.SourceDisplayName == "Meena").Contaminated);
        Assert.True(review.Candidates.Single(row => row.SourceDisplayName == "Drake").ImportantUnmatched);
        Assert.All(book.Cast.Roles.Where(role => role.Kind == CastRoleKind.Character), role =>
            Assert.Null(book.Cast.StateOf(role)!.Assignment));
    }

    [Fact]
    public void Exact_display_name_match_with_contaminated_alias_can_be_selected_as_uncertain()
    {
        CarriedCharacter[] previous =
        [
            Previous("s1", "Meena", 100),
            Previous("s2", "Vora", 90),
        ];
        CarriedAssignment[] assignments = [Manual("s1", Aria)];
        AnalysisResult analysis = Analysis(Character("1", "Meena", 100, aliases: ["Vora"]));
        CarryOverSource source = Source("previous-cast.json", previous, assignments);

        BookWorkflow workflow = Analyze(
            analysis,
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            source);
        CarryOverCandidate candidate = workflow.ReadSnapshot().CarryOverReview!.Candidates
            .Single(row => row.SourceDisplayName == "Meena");

        Assert.False(candidate.IsCertain);
        Assert.True(candidate.Ambiguous);
        Assert.True(candidate.Contaminated);
        Assert.True(candidate.CanSelect);
        Assert.True(workflow.SetCarryOverCandidateSelected(candidate.RoleKey, true));
        CarryOverRow row = CarryOverScreen.From(workflow.ReadSnapshot()).Rows
            .Single(item => item.RoleKey == candidate.RoleKey);
        Assert.True(row.Selected);
        Assert.True(row.CanToggle);
        Assert.True(workflow.ApplySelectedCarryOver());
        BookSnapshot applied = workflow.ReadSnapshot();
        CastRole role = applied.Cast.Roles.Single(item => item.RoleKey == candidate.RoleKey);
        Assert.Equal(Aria, applied.Cast.StateOf(role)!.Assignment!.Voice);
    }

    [Fact]
    public void Analysis_without_a_source_has_no_pending_review()
    {
        BookSnapshot book = Analyze(Analysis(Character("2", "Tom", 100))).ReadSnapshot();

        Assert.Null(book.CarryOverReview);
        Assert.Null(book.CarriedCast);
    }

    [Fact]
    public void Manual_source_voice_ignores_ban_accent_and_preference_without_assigning_it()
    {
        AnalysisResult analysis = Analysis(Character("2", "Tom", 100, pronouns: """{"he":2}"""));
        CarryOverSource source = Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Banned));
        var banned = new HashSet<VoiceReference> { Banned };

        BookSnapshot book = Analyze(
            analysis,
            CastingRegistry(Catalog(Record(Banned.VoiceId, VoiceAccent.Unknown, VoiceGender.Female))),
            source,
            excludedVoices: () => banned).ReadSnapshot();

        CarryOverCandidate candidate = Assert.Single(book.CarryOverReview!.Candidates);
        Assert.True(candidate.IsCertain);
        Assert.True(candidate.CanSelect);
        Assert.Null(book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == "2"))!.Assignment);
    }

    [Fact]
    public void Automatic_source_voice_must_remain_eligible_and_stays_unapplied()
    {
        AnalysisResult analysis = Analysis(Character("2", "Tom", 100, pronouns: """{"he":2}"""));
        CarryOverSource source = Source(
            "first.json",
            [Previous("1", "Tom", 100)],
            new CarriedAssignment("1", "1", Banned.Provider, Banned.VoiceId, "automatic"));
        var banned = new HashSet<VoiceReference> { Banned };

        BookSnapshot book = Analyze(
            analysis,
            CastingRegistry(Catalog(Record(Banned.VoiceId))),
            source,
            excludedVoices: () => banned).ReadSnapshot();

        CarryOverCandidate candidate = Assert.Single(book.CarryOverReview!.Candidates);
        Assert.False(candidate.CanSelect);
        Assert.Contains("banned", candidate.ConflictReason);
        Assert.Null(book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == "2"))!.Assignment);
    }

    [Fact]
    public void One_source_character_proposes_one_destination_and_the_exact_choice_is_selectable()
    {
        BookSnapshot book = Analyze(
            Analysis(Character("2", "Tom", 100), Character("3", "Tom", 90)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria))).ReadSnapshot();

        CarryOverCandidate candidate = Assert.Single(book.CarryOverReview!.Candidates);
        Assert.Equal("2", candidate.CharacterId);
        Assert.True(candidate.Ambiguous);
        Assert.True(candidate.CanSelect);
        Assert.False(candidate.ImportantUnmatched);
    }

    [Fact]
    public void Generic_aliases_do_not_recommend_and_important_source_becomes_an_issue()
    {
        BookSnapshot book = Analyze(
            Analysis(Character("2", "Alice", 100, aliases: ["Captain"])),
            CastingRegistry(Catalog()),
            Source("first.json", [Previous("1", "Bob", 60, "captain")])).ReadSnapshot();

        CarryOverCandidate candidate = Assert.Single(book.CarryOverReview!.Candidates);
        Assert.True(candidate.ImportantUnmatched);
        Assert.Equal("Bob", candidate.SourceDisplayName);
        Assert.False(candidate.CanSelect);
    }

    [Fact]
    public void Static_and_unknown_placeholder_rows_are_never_candidates()
    {
        BookSnapshot book = Analyze(
            Analysis(
                Character("2", "Narrator", 100),
                Character("3", "Fallback female", 100),
                Character("4", "Fallback male", 100),
                Character("5", "Unknown speaker", 100),
                Character("6", "Unknown (145)", 100, aliases: ["Tom"])),
            CastingRegistry(Catalog()),
            Source(
                "first.json",
                [
                    Previous("1", "Narrator", 100),
                    Previous("2", "Fallback female", 100),
                    Previous("3", "Fallback male", 100),
                    Previous("4", "Unknown speaker", 100),
                    Previous("5", "Unknown (145)", 100, "Tom"),
                ],
                Manual("narrator", NarratorVoice))).ReadSnapshot();

        Assert.Empty(book.CarryOverReview!.Candidates);
    }

    [Fact]
    public void A_source_voice_held_by_narrator_blocks_selection_without_moving_the_holder()
    {
        BookSnapshot book = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(NarratorVoice.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", NarratorVoice)),
            beforeAnalysis: workflow =>
                workflow.AssignVoice(
                    workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator),
                    NarratorVoice,
                    CastingChoices.None)).ReadSnapshot();

        CarryOverCandidate candidate = Assert.Single(book.CarryOverReview!.Candidates);
        Assert.False(candidate.CanSelect);
        Assert.Contains("Narrator", candidate.ConflictReason);
        Assert.Equal(
            new CastAssignment(NarratorVoice, VoiceProvenance.Manual),
            book.Cast.StateOf(book.Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator))!.Assignment);
        Assert.Null(book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == "2"))!.Assignment);
    }

    [Fact]
    public void A_fresh_import_clears_the_review_and_source_and_a_new_analysis_rebuilds_it()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));
        Assert.NotNull(workflow.ReadSnapshot().CarryOverReview);

        string otherDirectory = WorkPaths.NewCaseDirectory("carryover-fresh");
        string otherEpub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(otherDirectory, "other.epub");
        workflow.Import(otherEpub);
        BookSnapshot cleared = workflow.ReadSnapshot();
        Assert.Null(cleared.CarryOverReview);
        Assert.Null(cleared.CarryOver);

        workflow.AttachCarryOver(
            cleared.Import!.ConversionId,
            Source("second.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));
        workflow.Analyze();

        Assert.Equal("second.json", workflow.ReadSnapshot().CarryOverReview!.SourcePath);
    }
    [Fact]
    public void Deselecting_the_last_pending_candidate_clears_pending()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));

        Assert.True(workflow.SetCarryOverCandidateSelected("2", true));
        Assert.True(workflow.ReadSnapshot().CarryOverReview!.Pending);
        Assert.True(workflow.SetCarryOverCandidateSelected("2", false));

        CarryOverReview review = workflow.ReadSnapshot().CarryOverReview!;
        Assert.False(review.Pending);
        Assert.False(review.HasSelectedPending);
        Assert.DoesNotContain(workflow.StartGate(false).Problems, problem => problem.Contains("carry-over", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Select_certain_leaves_uncertain_unselected_and_apply_preserves_manual_provenance()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100), Character("3", "Huckleberry", 90, aliases: ["Huck"])),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Mira.VoiceId))),
            Source(
                "first.json",
                [Previous("1", "Tom", 100), Previous("2", "Finn", 100, "Huck")],
                Manual("1", Aria),
                Manual("2", Mira)));

        workflow.SelectCertainCarryOver();

        CarryOverReview selected = workflow.ReadSnapshot().CarryOverReview!;
        Assert.True(selected.Candidates.Single(row => row.CharacterId == "2").Selected);
        Assert.False(selected.Candidates.Single(row => row.CharacterId == "3").Selected);
        workflow.SetCarryOverCandidateSelected("3", true);
        Assert.True(workflow.ApplySelectedCarryOver());

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), AssignmentOf(book, "2"));
        Assert.Equal(new CastAssignment(Mira, VoiceProvenance.Manual), AssignmentOf(book, "3"));
        Assert.Equal(0, book.Cast.Round);
        Assert.All(book.CarryOverReview!.Candidates, row => Assert.True(row.Applied));
    }

    [Fact]
    public void Apply_saves_the_prior_assignment_and_drop_restores_it()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Mira.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));
        BookSnapshot before = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(before, "2"), Mira, CastingChoices.None);

        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), AssignmentOf(workflow.ReadSnapshot(), "2"));
        Assert.True(workflow.DropCarriedVoice("2"));

        BookSnapshot restored = workflow.ReadSnapshot();
        Assert.Equal(new CastAssignment(Mira, VoiceProvenance.Manual), AssignmentOf(restored, "2"));
        Assert.False(restored.CarryOverReview!.Candidates.Single().Applied);
        Assert.True(restored.CarryOverReview.Candidates.Single().Dropped);
        Assert.Empty(restored.CarriedCast!.AutomaticHints);
    }

    [Fact]
    public void Apply_preserves_automatic_provenance_and_publishes_its_hint()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source(
                "first.json",
                [Previous("1", "Tom", 100)],
                new CarriedAssignment("1", "1", Aria.Provider, Aria.VoiceId, "automatic")));

        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Automatic), AssignmentOf(book, "2"));
        Assert.Equal(Aria, book.CarriedCast!.AutomaticHints["2"]);
        Assert.Equal(VoiceProvenance.Automatic, book.CarryOverReview!.Candidates.Single().Provenance);
    }

    [Fact]
    public void Apply_refuses_a_voice_that_another_role_took_after_selection()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));
        workflow.SelectCertainCarryOver();
        BookSnapshot before = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(before, CastRoleKind.Narrator), Aria, CastingChoices.None);

        Assert.False(workflow.ApplySelectedCarryOver());

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Null(AssignmentOf(book, "2"));
        Assert.Contains("Narrator", book.CarryOverReview!.Candidates.Single().ConflictReason);
        Assert.True(book.CarryOverReview.Candidates.Single().Selected);
        Assert.False(book.CarryOverReview.Candidates.Single().Applied);
        Assert.True(workflow.SetCarryOverCandidateSelected("2", false));
        Assert.DoesNotContain(workflow.StartGate(false).Problems, problem => problem.Contains("carry-over", StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public void Apply_refuses_two_selected_candidates_that_would_share_one_voice()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100), Character("3", "Anna", 90)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source(
                "first.json",
                [Previous("1", "Tom", 100), Previous("2", "Anna", 90)],
                Manual("1", Aria),
                Manual("2", Aria)));
        workflow.SelectCertainCarryOver();

        Assert.False(workflow.ApplySelectedCarryOver());

        BookSnapshot book = workflow.ReadSnapshot();
        Assert.Null(AssignmentOf(book, "2"));
        Assert.Null(AssignmentOf(book, "3"));
        Assert.Contains(book.CarryOverReview!.Candidates, candidate => candidate.ConflictReason?.Contains("Another selected", StringComparison.Ordinal) == true);
    }


    [Fact]
    public void A_later_manual_voice_marks_the_carried_match_replaced_and_keeps_the_manual_voice()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Mira.VoiceId))),
            Source(
                "first.json",
                [Previous("1", "Tom", 100)],
                new CarriedAssignment("1", "1", Aria.Provider, Aria.VoiceId, "automatic")));
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());
        BookSnapshot applied = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(applied, "2"), Mira, CastingChoices.None);

        BookSnapshot replaced = workflow.ReadSnapshot();
        CarryOverCandidate candidate = replaced.CarryOverReview!.Candidates.Single();
        Assert.Equal(new CastAssignment(Mira, VoiceProvenance.Manual), AssignmentOf(replaced, "2"));
        Assert.True(candidate.Replaced);
        Assert.False(candidate.Stale);
        Assert.False(candidate.Applied);
        Assert.DoesNotContain("2", replaced.CarriedCast?.AutomaticHints.Keys ?? []);
    }

    [Fact]
    public void Refreshing_an_unchanged_fully_applied_review_stays_not_pending()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());
        Assert.False(workflow.ReadSnapshot().CarryOverReview!.Pending);

        Assert.True(workflow.RefreshCarryOverMatches());

        BookSnapshot book = workflow.ReadSnapshot();
        CarryOverCandidate candidate = book.CarryOverReview!.Candidates.Single();
        Assert.False(book.CarryOverReview.Pending);
        Assert.True(candidate.Applied);
        Assert.False(candidate.Stale);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), AssignmentOf(book, "2"));
    }

    [Fact]
    public void Refresh_after_rename_keeps_the_voice_stale_until_explicit_reconfirm()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());

        workflow.RenameCharacter("2", "Tommy");

        BookSnapshot renamed = workflow.ReadSnapshot();
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), AssignmentOf(renamed, "2"));
        Assert.True(renamed.CarryOverReview!.Candidates.Single().Stale);
        Assert.Contains("stale", workflow.StartGate(false).Problems.Single(problem => problem.Contains("carry-over", StringComparison.OrdinalIgnoreCase)), StringComparison.OrdinalIgnoreCase);
        Assert.True(workflow.RefreshCarryOverMatches());
        Assert.True(workflow.ReadSnapshot().CarryOverReview!.Candidates.Single(row => row.Applied).Stale);
        Assert.True(workflow.ReconfirmCarriedVoice("2"));

        BookSnapshot confirmed = workflow.ReadSnapshot();
        Assert.False(confirmed.CarryOverReview!.Candidates.Single(row => row.Applied).Stale);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), AssignmentOf(confirmed, "2"));
        Assert.DoesNotContain(workflow.StartGate(false).Problems, problem => problem.Contains("carry-over", StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public void Merge_keeps_the_accepted_voice_and_requires_refresh_then_reconfirm()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100), Character("3", "Anna", 90)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));
        workflow.SelectCertainCarryOver();
        Assert.True(workflow.ApplySelectedCarryOver());

        workflow.MergeCharacters("2", "3");

        BookSnapshot merged = workflow.ReadSnapshot();
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), AssignmentOf(merged, "2"));
        Assert.True(merged.CarryOverReview!.Candidates.Single(row => row.Applied).Stale);
        Assert.True(workflow.RefreshCarryOverMatches());
        Assert.True(workflow.ReadSnapshot().CarryOverReview!.Candidates.Single(row => row.Applied).Stale);
        Assert.True(workflow.ReconfirmCarriedVoice("2"));
        Assert.False(workflow.ReadSnapshot().CarryOverReview!.Candidates.Single(row => row.Applied).Stale);
        Assert.Equal(new CastAssignment(Aria, VoiceProvenance.Manual), AssignmentOf(workflow.ReadSnapshot(), "2"));
    }


    [Fact]
    public void Source_attachment_after_analysis_requires_refresh_and_source_change_invalidates_without_moving_voice()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId), Record(Mira.VoiceId))));
        BookSnapshot analyzed = workflow.ReadSnapshot();
        workflow.AssignVoice(Role(analyzed, "2"), Mira, CastingChoices.None);

        workflow.AttachCarryOver(analyzed.Import!.ConversionId, Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));

        Assert.Null(workflow.ReadSnapshot().CarryOverReview);
        Assert.True(workflow.RefreshCarryOverMatches());
        Assert.Single(workflow.ReadSnapshot().CarryOverReview!.Candidates);
        workflow.AttachCarryOver(analyzed.Import.ConversionId, Source("second.json", [Previous("1", "Ada", 100)], Manual("1", Aria)));

        BookSnapshot changed = workflow.ReadSnapshot();
        Assert.Null(changed.CarryOverReview);
        Assert.Equal(new CastAssignment(Mira, VoiceProvenance.Manual), AssignmentOf(changed, "2"));
    }

    [Fact]
    public void Selected_pending_blocks_conversion_but_unresolved_uncertain_does_not()
    {
        BookWorkflow workflow = Analyze(
            Analysis(Character("2", "Tom", 100)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria)));

        Assert.DoesNotContain(workflow.StartGate(false).Problems, problem => problem.Contains("carry-over", StringComparison.OrdinalIgnoreCase));
        workflow.SetCarryOverCandidateSelected("2", true);
        Assert.Contains(workflow.StartGate(false).Problems, problem => problem.Contains("selected carry-over", StringComparison.OrdinalIgnoreCase));
        Assert.True(workflow.ApplySelectedCarryOver());
        Assert.DoesNotContain(workflow.StartGate(false).Problems, problem => problem.Contains("carry-over", StringComparison.OrdinalIgnoreCase));
    }

    private static CastAssignment? AssignmentOf(BookSnapshot book, string roleKey) =>
        book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == roleKey))!.Assignment;

    private static CastRole Role(BookSnapshot book, string roleKey) =>
        book.Cast.Roles.Single(role => role.RoleKey == roleKey);

    private static CastRole Role(BookSnapshot book, CastRoleKind kind) =>
        book.Cast.Roles.Single(role => role.Kind == kind);


    private static BookWorkflow Analyze(
        AnalysisResult analysis,
        TtsProviderRegistry? providers = null,
        CarryOverSource? source = null,
        Func<IReadOnlySet<VoiceReference>>? excludedVoices = null,
        Action<BookWorkflow>? beforeAnalysis = null)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-pending");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        int conversion = 0;
        var workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            () => $"{ConversionId}-{++conversion}",
            (_, _, _, _) => analysis,
            providers: providers ?? CastingRegistry(Catalog()),
            excludedVoices: excludedVoices);
        workflow.RefreshCatalog(CancellationToken.None);
        beforeAnalysis?.Invoke(workflow);
        if (source is not null)
            workflow.AttachCarryOver(workflow.ReadSnapshot().Import!.ConversionId, source);
        workflow.Analyze();
        return workflow;
    }

    private static AnalysisResult Analysis(params CharacterReview[] characters) =>
        AnalysisResult.FromRows(characters, []);

    private static CharacterReview Character(
        string id,
        string name,
        int passages,
        string pronouns = "{}",
        params string[] aliases) =>
        new(
            id,
            name,
            passages,
            aliases,
            [],
            [],
            [id],
            new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                [id] = JsonSerializer.Deserialize<Dictionary<string, int>>(pronouns)!,
            },
            new Dictionary<string, string>(),
            new Dictionary<string, CastingPreference>());

    private static CarriedCharacter Previous(string id, string name, int passages, params string[] aliases) =>
        new(id, name, aliases, "", passages);

    private static CarryOverSource Source(
        string fileName,
        IReadOnlyList<CarriedCharacter> characters,
        params CarriedAssignment[] assignments) =>
        new(fileName, characters, assignments);

    private static CarriedAssignment Manual(string role, VoiceReference voice) =>
        new(role, role, voice.Provider, voice.VoiceId, "manual");

    private static VoiceCatalogRecord Record(
        string voiceId,
        VoiceAccent accent = VoiceAccent.Us,
        VoiceGender gender = VoiceGender.Male) =>
        new(
            new VoiceReference(EdgeId, voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            gender,
            accent,
            SourceRevision: "fixture-catalog",
            Available: true,
            ProblemReason: null);

    private static TtsCatalogResult Catalog(params VoiceCatalogRecord[] records) =>
        new(records, "fixture-catalog", DateTimeOffset.UnixEpoch);

    private static TtsProviderRegistry CastingRegistry(TtsCatalogResult catalog) =>
        ScriptedProviderDescriptions.CastingRegistry(new ScriptedProvider(catalog, NoSynthesis));

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A carry-over review test never synthesizes.");
}
