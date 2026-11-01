using System.Windows.Media;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The derived voice picker and the character assignment modal at the ViewModel seam over the real
/// fixture workers: the columns follow the registry's available providers in order, female then
/// male, on the provider's ground; the accent filter narrows every column and never rewrites an
/// assignment; a third provider's voices select and preview like the wired ones; the modal lists
/// the characters in the frozen analysis order and retargets the picker to one of them.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class VoicePickerColumnsTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (job, cancellation, progress) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            providers);
        workflow.Import(AnalysisFixtures.MergeEpub(caseDirectory, "columns.epub"));
        workflow.Analyze();
        return workflow;
    }

    private static CastingViewModel NewCasting(BookWorkflow workflow, TtsProviderRegistry providers) =>
        new(workflow, providers, action => action(), new ScriptedPreviewPlayer());

    /// <summary>
    /// An imported book with no analysis, which the picker does not need: the fixed role rows
    /// exist and the cast is editable, so a voice can be offered, selected, and previewed.
    /// </summary>
    private static BookWorkflow ImportedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _) => throw new InvalidOperationException("the picker slice never runs the analysis"),
            providers);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "third.epub"));
        return workflow;
    }

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    /// <summary>The columns the registry's captured descriptions imply: female then male, in
    /// registry order, for available providers only.</summary>
    private static (string Provider, VoiceGender Gender)[] DerivedColumns(TtsProviderRegistry providers) =>
        [.. providers.Descriptions
            .Where(description => description.Available)
            .SelectMany(description => new (string, VoiceGender)[]
            {
                (description.ProviderId, VoiceGender.Female),
                (description.ProviderId, VoiceGender.Male),
            })];

    private static TtsCatalogResult ThirdCatalog(params (string VoiceId, VoiceGender Gender)[] voices) => new(
        [.. voices.Select(voice => new VoiceCatalogRecord(
            new VoiceReference("third", voice.VoiceId),
            BuiltIn: true,
            voice.VoiceId,
            Description: null,
            voice.Gender,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog-1",
            Available: true,
            ProblemReason: null))],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static TtsSynthesisResult WavReply(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
        File.WriteAllBytes(request.DestinationPath, []);
        return new TtsSynthesisResult(
            request.Voice, request.DestinationPath, ScriptedProviderDescriptions.WavFormat, 0.1);
    }

    [Fact]
    public async Task The_columns_follow_the_registry_order_on_their_provider_ground()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-columns");
        var providers = new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // The registry holds one available provider, so it contributes its two columns in the
        // order every provider contributes them: female then male.
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => (column.Provider, column.Gender)));
        // The title is the provider id title-cased plus its gender, so the user-visible text is
        // the text the wired providers already showed.
        Assert.Equal(
            ["Edge female", "Edge male"],
            casting.PickerColumns.Select(column => column.Title).ToArray());
        // The ground is the column's provider colour, exposed as a brush so the view carries no
        // colour logic of its own.
        Assert.Equal(
            ["#FFEAF3FB", "#FFEAF3FB"],
            casting.PickerColumns.Select(column => ((SolidColorBrush)column.Ground).Color.ToString()).ToArray());
        // The flat rows are the columns in order, so a caller reading either sees one offer.
        Assert.Equal(
            casting.PickerColumns.SelectMany(column => column.Rows).Select(row => row.VoiceId),
            casting.Rows.Select(row => row.VoiceId));
    }

    [Fact]
    public async Task An_available_third_provider_contributes_two_columns_whose_voices_select_and_preview()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-third-provider");
        var third = new ScriptedProvider(
            ThirdCatalog(("third-female", VoiceGender.Female), ("third-male", VoiceGender.Male)),
            WavReply,
            ScriptedProviderDescriptions.Wav with { ProviderId = "third" });
        var providers = new TtsProviderRegistry(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            ScriptedProviderDescriptions.OfflineCastingProvider(),
            third);
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var player = new ScriptedPreviewPlayer();
        var casting = new CastingViewModel(workflow, providers, action => action(), player);

        // The catalog read goes through the workflow so the screen starts from it without a
        // background warm-up pass: this test is about the user's own preview recording.
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();

        // Registry order is column order, female then male, and the third provider's columns come
        // after the two wired ones because it reports itself available.
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => (column.Provider, column.Gender)));
        Assert.Equal(
            ["Edge female", "Edge male", "Phonon female", "Phonon male", "Third female", "Third male"],
            casting.PickerColumns.Select(column => column.Title).ToArray());
        CastingPickColumnViewModel thirdFemale = casting.PickerColumns
            .Single(column => column.Provider == "third" && column.Gender == VoiceGender.Female);
        CastingPickColumnViewModel thirdMale = casting.PickerColumns
            .Single(column => column.Provider == "third" && column.Gender == VoiceGender.Male);
        Assert.Contains(thirdFemale.Rows, row => row.VoiceId == "third-female");
        Assert.DoesNotContain(thirdFemale.Rows, row => row.VoiceId == "third-male");
        Assert.Contains(thirdMale.Rows, row => row.VoiceId == "third-male");
        // Every provider other than Edge keeps the light green ground.
        Assert.Equal("#FFE9F5EA", ((SolidColorBrush)thirdFemale.Ground).Color.ToString());

        // A third-provider voice is selectable and lands as the narrator's manual assignment.
        CastingRowViewModel female = Row(casting, "third-female");
        casting.SelectedRow = female;

        Assert.True(female.IsCurrentChoice);
        Assert.Equal(
            new CastAssignment(new VoiceReference("third", "third-female"), VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);

        // And it is previewable: the preview request reached that provider, which wrote a
        // temporary, and the player opened the committed entry the cache renamed it to.
        CastingRowViewModel male = Row(casting, "third-male");
        await casting.PreviewAsync(male);

        TtsSynthesisRequest request = Assert.Single(third.Requests);
        Assert.Equal(new VoiceReference("third", "third-male"), request.Voice);
        string providerFolder = Path.Combine(workflow.DataRoot, "previews", "third");
        Assert.StartsWith(providerFolder + Path.DirectorySeparatorChar, request.DestinationPath, StringComparison.Ordinal);
        Assert.EndsWith(".tmp", request.DestinationPath, StringComparison.Ordinal);
        string entry = Assert.Single(player.OpenedPaths);
        Assert.StartsWith(providerFolder + Path.DirectorySeparatorChar, entry, StringComparison.Ordinal);
        Assert.True(File.Exists(entry));
        Assert.NotEqual(request.DestinationPath, entry);
    }

    [Fact]
    public async Task The_accent_filter_hides_a_voice_from_every_column_without_changing_an_assignment()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("picker-column-filter");
        var providers = new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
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
        var providers = new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        BookWorkflow workflow = AnalyzedWorkflow(caseDirectory, providers);
        CastingViewModel casting = NewCasting(workflow, providers);
        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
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
}
