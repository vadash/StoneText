using System.Windows.Media;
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
/// The four-column voice picker and the character assignment modal at the ViewModel seam over the
/// real fixture workers: the columns keep their fixed provider-then-gender order on their
/// provider's ground; the accent filter narrows every column and never rewrites an assignment; the
/// modal lists the characters in the frozen analysis order and retargets the picker to one of them.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class VoicePickerColumnsTests
{
    private const string MergeChapter1Body =
        "Tom said, \"Where is Anna?\" Annamary answered, \"She left.\" Anna spoke, \"Here.\"";
    private const string MergeChapter2Body =
        "Tom left, \"Bye.\" \"Why?\" asked Anna. Annamary said, \"Goodbye now.\" \"Quiet,\" whispered Annamary.";

    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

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
            .Build(caseDirectory, "columns.epub");
        workflow.Import(epub);
        workflow.Analyze();
        return workflow;
    }

    private static CastingViewModel NewCasting(BookWorkflow workflow, TtsProviderRegistry providers) =>
        new(workflow, providers, action => action(), new NeverPlayer());

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    [Fact]
    public async Task The_four_columns_exist_in_fixed_order_on_their_provider_ground()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-columns");
        var providers = new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);

        await casting.RefreshAsync();

        Assert.Equal(
            ["Edge female", "Edge male", "Phonon female", "Phonon male"],
            casting.PickerColumns.Select(column => column.Title).ToArray());
        Assert.Equal([true, true, false, false], casting.PickerColumns.Select(column => column.IsEdge).ToArray());
        // The ground is the column's provider colour, exposed as a brush so the view carries no
        // colour logic of its own.
        Assert.Equal(
            ["#FFEAF3FB", "#FFEAF3FB", "#FFE9F5EA", "#FFE9F5EA"],
            casting.PickerColumns.Select(column => ((SolidColorBrush)column.Ground).Color.ToString()).ToArray());
        // The flat rows are the columns in order, so a caller reading either sees one offer.
        Assert.Equal(
            casting.PickerColumns.SelectMany(column => column.Rows).Select(row => row.VoiceId),
            casting.Rows.Select(row => row.VoiceId));
    }

    [Fact]
    public async Task The_accent_filter_hides_a_voice_from_every_column_without_changing_an_assignment()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-column-filter");
        var providers = new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);
        await casting.RefreshAsync();
        casting.IsOtherAccentsEnabled = true;
        casting.SelectedRow = Row(casting, "de-DE-KatjaNeural");
        Assert.Equal(
            new VoiceReference("edge", "de-DE-KatjaNeural"),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);

        casting.IsOtherAccentsEnabled = false;

        // The filter only narrows what is offered: the saved choice keeps its column place, stays
        // selected, and the workflow's assignment is untouched by the filter.
        Assert.DoesNotContain(casting.PickerColumns.SelectMany(column => column.Rows),
            row => row.VoiceId == "en-AU-NatashaNeural");
        CastingRowViewModel katja = Row(casting, "de-DE-KatjaNeural");
        Assert.Contains(katja, casting.PickerColumns[0].Rows);
        Assert.True(katja.IsCurrentChoice);
        Assert.Same(katja, casting.SelectedRow);
        Assert.Equal(
            new VoiceReference("edge", "de-DE-KatjaNeural"),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
    }

    [Fact]
    public async Task The_modal_lists_characters_in_the_frozen_order_and_retargets_the_picker()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-modal");
        var providers = new TtsProviderRegistry(new EdgeProvider(FixtureOptions("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);
        await casting.RefreshAsync();
        string[] frozenOrder = workflow.ReadSnapshot().Cast.Roles
            .Where(role => role.Kind == CastRoleKind.Character)
            .Select(role => role.CharacterId!)
            .ToArray();
        List<bool> modalEvents = [];
        casting.AssignmentModalChanged += open => modalEvents.Add(open);

        casting.OpenAssignmentCommand.Execute(null);

        Assert.True(casting.IsAssignmentModalOpen);
        Assert.Equal([true], modalEvents);
        // Characters only, in the order frozen when analysis finished, never the fixed role rows.
        Assert.Equal(frozenOrder, casting.ModalRows.Select(row => row.CharacterId).ToArray());
        Assert.Equal($"CastingModalRow:{frozenOrder[0]}", casting.ModalRows[0].AutomationId);
        CastingModalRowViewModel target = casting.ModalRows[0];

        casting.CloseAssignmentCommand.Execute(null);
        Assert.False(casting.IsAssignmentModalOpen);
        casting.OpenAssignmentCommand.Execute(null);
        // The modal row's own command is the same action XAML binds, so a button and the
        // programmatic entry point cannot diverge.
        target.AssignCommand.Execute(null);

        // The modal closes and the picker now assigns to that character, so one pick lands there.
        Assert.False(casting.IsAssignmentModalOpen);
        Assert.Equal([true, false, true, false], modalEvents);
        Assert.Same(casting.RoleRows[4], casting.SelectedRoleRow);
        Row(casting, "en-GB-RyanNeural").SelectCommand.Execute(null);
        Assert.Equal(
            new VoiceReference("edge", "en-GB-RyanNeural"),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[4])?.Assignment!.Voice);
        Assert.Equal("en-GB-RyanNeural (edge)", target.AssignmentText);
        // The modal list did not rebuild when the assignment landed: the frozen order stands.
        Assert.Equal(frozenOrder, casting.ModalRows.Select(row => row.CharacterId).ToArray());
        // Nor does a filter edit rebuild it, because the filter governs the picker's offer only.
        CastingModalRowViewModel[] beforeFilter = [.. casting.ModalRows];
        casting.IsOtherAccentsEnabled = true;
        Assert.Equal(beforeFilter, casting.ModalRows);
        Assert.Same(target, casting.ModalRows[0]);
    }

    /// <summary>The playback seam stub for tests that never preview.</summary>
    private sealed class NeverPlayer : IPreviewPlayer
    {
        public event Action<string>? OpenFailed;

        public void FailOpen(string message) => OpenFailed?.Invoke(message);

        public void Open(string path) => throw new NotSupportedException("Column tests never preview.");

        public void Play()
        {
        }

        public void Close()
        {
        }
    }
}
