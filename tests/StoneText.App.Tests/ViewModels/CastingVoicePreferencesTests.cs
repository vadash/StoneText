using StoneText.App.Analysis;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The casting picker's per-voice preferences at the ViewModel seam: a ban writes config.json at
/// once, tags the row, and changes no assignment, readiness, or cast round; allowing removes the
/// record again; a note saves trimmed, clears when empty, and joins the name filter; a banned or
/// multilingual voice stays hand-assignable; and a refused write leaves the row as it stood and
/// reports through the screen's one failure line. Every case uses a real
/// <see cref="ConfigDocument"/> over a temporary directory, so the file itself is the evidence.
/// </summary>
public sealed class CastingVoicePreferencesTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Guy = new("edge", "en-US-GuyNeural");
    private static readonly VoiceReference AvaMultilingual = new("edge", "en-US-AvaMultilingualNeural");

    private const string Chapter1Body = "Tom spoke. \"Hello,\" said Tom. \"Hi,\" said Anna.";
    private const string Chapter2Body = "Anna left. \"Why?\" asked Tom.";

    private const string CannedJson = """
        {"characters":[
          {"character_id":"3","display_name":"Tom","passage_count":2,"aliases":["Tommy"],
           "samples":["\"Hello,\"","\"Why?\""],
           "spans":[{"spine_index":0,"char_start":26,"char_end":34},
                    {"spine_index":1,"char_start":26,"char_end":32}],
           "pronouns":{"he":1,"his":1}},
          {"character_id":"12","display_name":"Anna","passage_count":2,"aliases":["Annette"],
           "samples":["\"Hi,\""],
           "spans":[{"spine_index":0,"char_start":45,"char_end":50}],
           "pronouns":{"she":3}}
        ]}
        """;

    private static void MarshalInline(Action action) => action();

    private sealed record Screen(
        string Directory,
        BookWorkflow Workflow,
        ConfigDocument Document,
        CastingViewModel Casting);

    private const string SystemCannedJson = """
        {"characters":[
          {"character_id":"System","display_name":"System","passage_count":2,"aliases":[],
           "samples":["\"Hello,\"","\"Why?\""],
           "spans":[{"spine_index":0,"char_start":26,"char_end":34},
                    {"spine_index":1,"char_start":26,"char_end":32}],
           "pronouns":{"he":1,"his":1}}
        ]}
        """;

    private static Screen NewScreen(string name, string cannedJson, params VoicePreference[] voices) =>
        NewScreenCore(name, cannedJson, voices);

    private static Screen NewScreen(string name, params VoicePreference[] voices) =>
        NewScreenCore(name, CannedJson, voices);

    private static Screen NewScreenCore(string name, string cannedJson, VoicePreference[] voices)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(name);
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var document = new ConfigDocument(
            TestSettings.Config(caseDirectory) with { Voices = voices }, caseDirectory);
        var providers = new TtsProviderRegistry(new ScriptedProvider(
            Catalog(), NoSynthesis, ScriptedProviderDescriptions.Edge));
        BookWorkflow workflow = BookWorkflowFixture.Analyzed(
            EpubBuilder.Book()
                .AddChapter("Text/ch01.xhtml", Chapter1Body)
                .AddChapter("Text/ch02.xhtml", Chapter2Body)
                .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
                .Build(caseDirectory, "voices.epub"),
            (job, _, _, _) =>
            {
                File.WriteAllText(job.ResultFile, cannedJson);
                return AnalysisResult.FromJson(cannedJson, job.ResultFile);
            },
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers,
            excludedVoices: () => document.BannedReferences);
        // The catalog read goes through the workflow so the picker starts filled and no
        // background warm-up pass owns the preview cache this slice never plays.
        workflow.RefreshCatalog(CancellationToken.None);
        var casting = TestViewModels.Casting(
            workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), document);
        return new(caseDirectory, workflow, document, casting);
    }

    private static TtsCatalogResult Catalog() => new(
        [
            Record(Aria, "Aria", VoiceGender.Female),
            Record(Guy, "Guy", VoiceGender.Male),
            Record(AvaMultilingual, "Ava (Multilingual)", VoiceGender.Female, multilingual: true),
        ],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(
        VoiceReference voice, string displayName, VoiceGender gender, bool multilingual = false) => new(
        voice,
        BuiltIn: true,
        displayName,
        Description: null,
        gender,
        VoiceAccent.Us,
        SourceRevision: "fixture-catalog-1",
        Available: true,
        ProblemReason: null,
        Multilingual: multilingual);

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
        throw new NotSupportedException("This slice never synthesizes a preview.");

    private static CastingRowViewModel Row(CastingViewModel casting, VoiceReference voice) =>
        casting.Rows.Single(row => row.Reference == voice);

    private static CastRoleRowViewModel Narrator(CastingViewModel casting) =>
        casting.RoleRows.Single(row => row.Kind == CastRoleKind.Narrator);

    private static string ConfigPath(Screen screen) => Path.Combine(screen.Directory, "config.json");

    private static string ConfigText(Screen screen) => File.ReadAllText(ConfigPath(screen));

    [Fact]
    public void Banning_a_voice_writes_the_configuration_and_tags_the_row()
    {
        Screen screen = NewScreen("voice-ban-write");
        CastingRowViewModel row = Row(screen.Casting, Aria);

        row.BanCommand.Execute(null);

        Assert.True(row.IsBanned);
        Assert.True(screen.Document.IsBanned(Aria));
        Assert.Equal("banned", row.ExclusionTag);
        Assert.True(row.HasExclusionTag);
        Assert.Contains("banned from automatic casting", row.AccessibleName, StringComparison.Ordinal);
        string text = ConfigText(screen);
        Assert.Contains("\"banned\": true", text, StringComparison.Ordinal);
        Assert.Contains(Aria.VoiceId, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Allowing_a_banned_voice_removes_its_record()
    {
        Screen screen = NewScreen("voice-ban-remove");
        CastingRowViewModel row = Row(screen.Casting, Aria);

        row.BanCommand.Execute(null);
        row.BanCommand.Execute(null);

        Assert.False(row.IsBanned);
        Assert.False(screen.Document.IsBanned(Aria));
        Assert.Equal("", row.ExclusionTag);
        Assert.False(row.HasExclusionTag);
        Assert.DoesNotContain(Aria.VoiceId, ConfigText(screen), StringComparison.Ordinal);
    }

    [Fact]
    public void A_ban_leaves_the_assignment_readiness_and_round_alone()
    {
        Screen screen = NewScreen("voice-ban-assignment");
        CastingViewModel casting = screen.Casting;
        CastRoleRowViewModel narrator = Narrator(casting);
        casting.SelectedRoleRow = narrator;
        casting.SelectedRow = Row(casting, Aria);
        CastSnapshot before = screen.Workflow.ReadSnapshot().Cast;
        CastAssignment assignment = Assert.IsType<CastAssignment>(before.StateOf(narrator.Role)?.Assignment);
        string readiness = casting.ReadinessText;

        Row(casting, Aria).BanCommand.Execute(null);

        CastSnapshot after = screen.Workflow.ReadSnapshot().Cast;
        Assert.Equal(assignment, after.StateOf(narrator.Role)?.Assignment);
        Assert.Equal(readiness, casting.ReadinessText);
        Assert.Equal(before.Round, after.Round);
        Assert.Equal(before.Readiness.Complete, after.Readiness.Complete);
    }

    [Fact]
    public void A_note_saves_trimmed_and_clears_when_empty()
    {
        Screen screen = NewScreen("voice-note-save");
        CastingRowViewModel row = Row(screen.Casting, Aria);

        row.BeginNoteCommand.Execute(null);
        Assert.True(row.IsEditingNote);
        row.NoteDraft = "  warm and steady  ";
        row.CommitNoteCommand.Execute(null);

        Assert.False(row.IsEditingNote);
        Assert.Equal("warm and steady", row.NoteText);
        Assert.True(row.HasNote);
        Assert.Contains("\"note\": \"warm and steady\"", ConfigText(screen), StringComparison.Ordinal);

        row.BeginNoteCommand.Execute(null);
        Assert.Equal("warm and steady", row.NoteDraft);
        row.NoteDraft = "   ";
        row.CommitNoteCommand.Execute(null);

        Assert.False(row.IsEditingNote);
        Assert.False(row.HasNote);
        Assert.Equal("", row.NoteText);
        Assert.DoesNotContain(Aria.VoiceId, ConfigText(screen), StringComparison.Ordinal);
    }

    [Fact]
    public void Cancelling_the_note_editor_drops_the_draft()
    {
        Screen screen = NewScreen("voice-note-cancel");
        CastingRowViewModel row = Row(screen.Casting, Aria);

        row.BeginNoteCommand.Execute(null);
        row.NoteDraft = "draft only";
        row.CancelNoteCommand.Execute(null);

        Assert.False(row.IsEditingNote);
        Assert.False(row.HasNote);
        Assert.Equal("", row.NoteDraft);
        Assert.False(File.Exists(ConfigPath(screen)));
    }

    [Fact]
    public void The_name_filter_matches_a_voice_note()
    {
        Screen screen = NewScreen("voice-note-filter");
        CastingViewModel casting = screen.Casting;
        CastingRowViewModel row = Row(casting, Aria);
        row.BeginNoteCommand.Execute(null);
        row.NoteDraft = "warm";
        row.CommitNoteCommand.Execute(null);

        casting.NameFilter = "WARM";

        Assert.Contains(casting.Rows, candidate => candidate.Reference == Aria);
        Assert.DoesNotContain(casting.Rows, candidate => candidate.Reference == Guy);

        // Clearing the note under the live filter rebuilds the offer, so the row leaves at once.
        CastingRowViewModel filtered = Row(casting, Aria);
        filtered.BeginNoteCommand.Execute(null);
        filtered.NoteDraft = "";
        filtered.CommitNoteCommand.Execute(null);

        Assert.DoesNotContain(casting.Rows, candidate => candidate.Reference == Aria);
    }

    [Fact]
    public void A_banned_voice_stays_selectable_by_hand()
    {
        Screen screen = NewScreen(
            "voice-ban-manual", new VoicePreference(Aria.Provider, Aria.VoiceId, Banned: true, Note: null));
        CastingViewModel casting = screen.Casting;
        CastingRowViewModel row = Row(casting, Aria);
        Assert.True(row.IsBanned);
        Assert.True(row.IsSelectable);

        CastRoleRowViewModel narrator = Narrator(casting);
        casting.SelectedRoleRow = narrator;
        casting.SelectedRow = row;

        Assert.Equal(Aria, screen.Workflow.ReadSnapshot().Cast.StateOf(narrator.Role)?.Assignment?.Voice);
        Assert.True(row.IsCurrentChoice);
    }

    [Fact]
    public void A_multilingual_voice_is_tagged_and_stays_hand_assignable()
    {
        Screen screen = NewScreen("voice-multilingual");
        CastingViewModel casting = screen.Casting;
        CastingRowViewModel row = Row(casting, AvaMultilingual);

        Assert.True(row.IsMultilingual);
        Assert.Equal("multilingual", row.ExclusionTag);
        Assert.Contains("multilingual", row.AccessibleName, StringComparison.Ordinal);

        CastRoleRowViewModel narrator = Narrator(casting);
        casting.SelectedRoleRow = narrator;
        casting.SelectedRow = row;
        Assert.Equal(AvaMultilingual, screen.Workflow.ReadSnapshot().Cast.StateOf(narrator.Role)?.Assignment?.Voice);

        row.BanCommand.Execute(null);
        Assert.Equal("banned · multilingual", row.ExclusionTag);
        Assert.Equal("banned · multilingual", Row(casting, AvaMultilingual).ExclusionTag);
    }

    [Fact]
    public void Assigning_a_static_role_remembers_the_voice_in_the_configuration()
    {
        Screen screen = NewScreen("voice-remember-static");
        CastingViewModel casting = screen.Casting;
        CastRoleRowViewModel narrator = Narrator(casting);

        casting.SelectedRoleRow = narrator;
        casting.SelectedRow = Row(casting, Aria);

        Assert.Equal(
            new RememberedVoice("narrator", Aria.Provider, Aria.VoiceId),
            Assert.Single(screen.Document.RememberedVoices));
        string text = ConfigText(screen);
        Assert.Contains("\"remembered_voices\": [", text, StringComparison.Ordinal);
        Assert.Contains("\"role\": \"narrator\"", text, StringComparison.Ordinal);
        Assert.Equal(Aria, screen.Workflow.ReadSnapshot().Cast.StateOf(narrator.Role)?.Assignment?.Voice);
    }

    [Fact]
    public void Assigning_the_system_character_remembers_the_system_voice()
    {
        Screen screen = NewScreen("voice-remember-system", SystemCannedJson);
        CastingViewModel casting = screen.Casting;
        CastRoleRowViewModel system = casting.RoleRows.Single(row =>
            row.Kind == CastRoleKind.Character && row.Role.DisplayName == "System");

        casting.SelectedRoleRow = system;
        casting.SelectedRow = Row(casting, Aria);

        Assert.Equal(
            new RememberedVoice("system", Aria.Provider, Aria.VoiceId),
            Assert.Single(screen.Document.RememberedVoices));
        Assert.Equal(Aria, screen.Workflow.ReadSnapshot().Cast.StateOf(system.Role)?.Assignment?.Voice);
    }

    [Fact]
    public void Assigning_a_character_never_remembers_a_voice()
    {
        Screen screen = NewScreen("voice-remember-character");
        CastingViewModel casting = screen.Casting;
        CastRoleRowViewModel character =
            casting.RoleRows.First(row => row.Kind == CastRoleKind.Character);

        casting.SelectedRoleRow = character;
        casting.SelectedRow = Row(casting, Guy);

        Assert.Empty(screen.Document.RememberedVoices);
        Assert.Equal(Guy, screen.Workflow.ReadSnapshot().Cast.StateOf(character.Role)?.Assignment?.Voice);
    }

    [Fact]
    public void A_refused_remembered_write_keeps_the_assignment_and_reports()
    {
        Screen screen = NewScreen("voice-remember-refused");
        Directory.CreateDirectory(ConfigPath(screen));
        List<string> failures = [];
        screen.Casting.FailureRecorded += failures.Add;
        CastRoleRowViewModel narrator = Narrator(screen.Casting);

        screen.Casting.SelectedRoleRow = narrator;
        screen.Casting.SelectedRow = Row(screen.Casting, Aria);

        Assert.Equal(Aria, screen.Workflow.ReadSnapshot().Cast.StateOf(narrator.Role)?.Assignment?.Voice);
        string failure = Assert.Single(failures);
        Assert.Contains("configuration file could not be written", failure, StringComparison.Ordinal);
        Assert.Equal(failure, screen.Casting.CastingFailureText);
    }

    [Fact]
    public void A_refused_write_leaves_the_row_unchanged_and_reports()
    {
        Screen screen = NewScreen("voice-preferences-refused");
        // A directory where the file belongs makes every write fail after the fact.
        Directory.CreateDirectory(ConfigPath(screen));
        List<string> failures = [];
        screen.Casting.FailureRecorded += failures.Add;
        CastingRowViewModel row = Row(screen.Casting, Aria);

        row.BanCommand.Execute(null);

        Assert.False(row.IsBanned);
        Assert.Equal("", row.ExclusionTag);
        string failure = Assert.Single(failures);
        Assert.Contains("configuration file could not be written", failure, StringComparison.Ordinal);
        Assert.Equal(failure, screen.Casting.CastingFailureText);

        row.BeginNoteCommand.Execute(null);
        row.NoteDraft = "warm";
        row.CommitNoteCommand.Execute(null);

        Assert.True(row.IsEditingNote);
        Assert.False(row.HasNote);
        Assert.Equal(2, failures.Count);
    }
}
