using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// R10 at the ViewModel seam over the real fixture workers: one whole cast is driven through the
/// public screen — the four fixed rows by manual role/picker picks, one character through the
/// assignment modal and a following pick, and the rest by a single automatic fill under the
/// broadened accent filter — and the workflow's own cast state and readiness are then asserted, so
/// the proof never rests on the screen's mirror of the product state.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastingSeamTests
{
    // The canned three-character book the other casting fixtures drive: Tom (he/his → male),
    // Anna (she/her → female), and Annamary (absent evidence → unrestricted) at two dialogue
    // passages each, so the frozen character order is 3, 12, 15.
    private const string MergeChapter1Body =
        "Tom said, \"Where is Anna?\" Annamary answered, \"She left.\" Anna spoke, \"Here.\"";
    private const string MergeChapter2Body =
        "Tom left, \"Bye.\" \"Why?\" asked Anna. Annamary said, \"Goodbye now.\" \"Quiet,\" whispered Annamary.";

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Katja = new("edge", "de-DE-KatjaNeural");
    private static readonly VoiceReference NoGender = new("edge", "xx-XX-NoGenderNeural");
    private static readonly VoiceReference FemaleFallback = new("phonon", ScriptedProviderDescriptions.FemaleFallbackVoice);
    private static readonly VoiceReference MaleFallback = new("phonon", ScriptedProviderDescriptions.MaleFallbackVoice);

    private static EdgeProviderOptions FixtureOptions(string mode) =>
        EdgeCatalogTests.Options(mode) with
        {
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
        };

    private static AnalysisResult FixtureAnalyze(
        AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        client.Run(new WorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "attribution_worker.py"),
            WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "analysis", "booknlp_output_merge"),
            ResultFile = job.ResultFile,
            ModelsRoot = Path.GetDirectoryName(job.InputFile)!,
            HandshakeTimeout = TimeSpan.FromSeconds(60),
            TotalTimeout = TimeSpan.FromMinutes(5),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(
            dataRoot, () => Guid.NewGuid().ToString("D"), FixtureAnalyze, providers);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", MergeChapter1Body)
            .AddChapter("Text/ch02.xhtml", MergeChapter2Body)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "seam.epub");
        workflow.Import(epub);
        workflow.Analyze();
        return workflow;
    }

    private static CastingViewModel NewCasting(BookWorkflow workflow, TtsProviderRegistry providers) =>
        new(workflow, providers, MarshalInline, new NeverPlayer());

    private static void MarshalInline(Action action) => action();

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static CastRole FixedRole(CastSnapshot cast, CastRoleKind kind) =>
        cast.Roles.Single(role => role.Kind == kind);

    private static CastRole CharacterRole(CastSnapshot cast, string characterId) =>
        cast.Roles.Single(role => role.CharacterId == characterId);

    private static CastAssignment AssignmentOf(CastSnapshot cast, CastRole role) =>
        cast.StateOf(role)?.Assignment
        ?? throw new InvalidOperationException($"{role.DisplayName} holds no voice.");

    private static void AssertManual(CastSnapshot cast, CastRole role, VoiceReference voice) =>
        Assert.Equal(new CastAssignment(voice, VoiceProvenance.Manual), cast.StateOf(role)?.Assignment);

    [Fact]
    public async Task The_whole_cast_is_driven_through_the_picker_and_one_automatic_fill_reads_ready()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-seam");
        TtsProviderRegistry providers =
            ScriptedProviderDescriptions.CastingRegistry(new EdgeProvider(FixtureOptions("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);

        await casting.RefreshAsync();
        // The broadened filter is what offers the off-US/UK voices this cast still needs; the
        // automatic pass reads the same selection the filter publishes.
        casting.IsOtherAccentsEnabled = true;

        // The four fixed rows through the role/picker pair. The fallback rows take their own
        // gendered offline voice, and the narrator and unknown speaker take the two Edge voices
        // that leave both character pools intact.
        casting.SelectedRoleRow = casting.RoleRows[0];
        casting.SelectedRow = Row(casting, Aria.VoiceId);
        casting.SelectedRoleRow = casting.RoleRows[1];
        casting.SelectedRow = Row(casting, FemaleFallback.VoiceId);
        casting.SelectedRoleRow = casting.RoleRows[2];
        casting.SelectedRow = Row(casting, MaleFallback.VoiceId);
        casting.SelectedRoleRow = casting.RoleRows[3];
        casting.SelectedRow = Row(casting, NoGender.VoiceId);

        // Exactly one character through the modal: the modal row retargets the picker to that
        // character and closes, and the following pick is what lands the voice.
        CastingModalRowViewModel modalRow = casting.ModalRows.Single(row => row.CharacterId == "15");
        casting.OpenAssignmentCommand.Execute(null);
        Assert.True(casting.IsAssignmentModalOpen);
        modalRow.AssignCommand.Execute(null);
        Assert.False(casting.IsAssignmentModalOpen);
        Assert.Equal("15", casting.SelectedRoleRow?.Role.CharacterId);
        Row(casting, Katja.VoiceId).SelectCommand.Execute(null);

        CastSnapshot afterModal = workflow.ReadSnapshot().Cast;
        AssertManual(afterModal, CharacterRole(afterModal, "15"), Katja);

        // Exactly one automatic fill, over the characters still without a manual voice.
        casting.AutoCastCommand.Execute(null);

        CastSnapshot cast = workflow.ReadSnapshot().Cast;
        Assert.Equal(7, cast.Roles.Count);
        Assert.All(cast.Roles, role => Assert.NotNull(cast.StateOf(role)?.Assignment));

        AssertManual(cast, FixedRole(cast, CastRoleKind.Narrator), Aria);
        AssertManual(cast, FixedRole(cast, CastRoleKind.FallbackFemale), FemaleFallback);
        AssertManual(cast, FixedRole(cast, CastRoleKind.FallbackMale), MaleFallback);
        AssertManual(cast, FixedRole(cast, CastRoleKind.UnknownSpeaker), NoGender);
        AssertManual(cast, CharacterRole(cast, "15"), Katja);

        // The two characters the pass filled: distinct automatic voices that are none of the
        // manual picks. That list carries the two reserved fallback voices too, so a pass can
        // never have taken one of its own reservations.
        VoiceReference[] manualVoices = [Aria, FemaleFallback, MaleFallback, NoGender, Katja];
        CastAssignment[] automatic = [.. cast.Roles
            .Where(role => role.Kind == CastRoleKind.Character && role.CharacterId != "15")
            .Select(role => AssignmentOf(cast, role))];
        Assert.Equal(2, automatic.Length);
        Assert.All(automatic, assignment => Assert.Equal(VoiceProvenance.Automatic, assignment.Provenance));
        Assert.Equal(automatic.Length, automatic.Select(assignment => assignment.Voice).Distinct().Count());
        Assert.All(automatic, assignment => Assert.DoesNotContain(assignment.Voice, manualVoices));

        Assert.True(casting.IsReady);
        Assert.Equal("The cast is ready.", casting.ReadinessText);
        Assert.Empty(workflow.ReadSnapshot().Cast.Readiness.Problems);
        Assert.True(workflow.ReadSnapshot().Cast.Readiness.Complete);
    }

    /// <summary>The playback seam stub for tests that never preview.</summary>
    private sealed class NeverPlayer : IPreviewPlayer
    {
        public event Action<string>? OpenFailed;

        public void FailOpen(string message) => OpenFailed?.Invoke(message);

        public void Open(string path) => throw new NotSupportedException("Seam tests never preview.");

        public void Play()
        {
        }

        public void Close()
        {
        }
    }
}
