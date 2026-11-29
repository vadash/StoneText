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
    public void One_source_character_cannot_seed_two_destination_characters()
    {
        BookSnapshot book = Analyze(
            Analysis(Character("2", "Tom", 100), Character("3", "Tom", 90)),
            CastingRegistry(Catalog(Record(Aria.VoiceId))),
            Source("first.json", [Previous("1", "Tom", 100)], Manual("1", Aria))).ReadSnapshot();

        CarryOverCandidate candidate = Assert.Single(book.CarryOverReview!.Candidates);
        Assert.Equal("2", candidate.CharacterId);
        Assert.True(candidate.Ambiguous);
        Assert.False(candidate.CanSelect);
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
