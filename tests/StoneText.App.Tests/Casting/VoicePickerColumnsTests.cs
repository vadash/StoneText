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
/// The derived voice picker at the ViewModel seam over the real fixture workers: the columns
/// follow the registry's providers in order, one column each with a female section above a male
/// section; the accent selection narrows every section and never rewrites an assignment; and a
/// third provider's voices select and preview like the wired ones.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class VoicePickerColumnsTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");

    private static BookWorkflow AnalyzedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "columns.epub"),
            (job, cancellation, progress, _) => AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            providers);
        return workflow;
    }

    private static CastingViewModel NewCasting(BookWorkflow workflow, TtsProviderRegistry providers) =>
        new(workflow, providers, action => action(), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

    /// <summary>
    /// An imported book with no analysis, which the picker does not need: the fixed role rows
    /// exist and the cast is editable, so a voice can be offered, selected, and previewed.
    /// </summary>
    private static BookWorkflow ImportedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) => throw new InvalidOperationException("the picker slice never runs the analysis"),
            providers);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "third.epub"));
        return workflow;
    }

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    /// <summary>The provider columns the registry's captured descriptions imply: one per provider,
    /// in registry order, whether or not it can run.</summary>
    private static string[] DerivedProviders(TtsProviderRegistry providers) =>
        [.. providers.Descriptions.Select(description => description.ProviderId)];

    /// <summary>Every picker row in display order: each provider column, female then male.</summary>
    private static IEnumerable<CastingRowViewModel> OfferedRows(CastingViewModel casting) =>
        casting.PickerColumns.SelectMany(column => column.Sections).SelectMany(section => section.Rows);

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

        // The registry holds one available provider, so it contributes one column whose sections
        // keep the fixed order: female above male.
        Assert.Equal(
            DerivedProviders(providers),
            casting.PickerColumns.Select(column => column.Provider).ToArray());
        // The column names the provider, and each section keeps the provider-plus-gender title.
        Assert.Equal(["Edge"], casting.PickerColumns.Select(column => column.Title).ToArray());
        Assert.Equal(
            ["female", "male"],
            casting.PickerColumns[0].Sections.Select(section => section.GenderWord).ToArray());
        Assert.Equal(
            ["Edge female", "Edge male"],
            casting.PickerColumns[0].Sections.Select(section => section.Title).ToArray());
        // The provider cue is a flag, so the view picks the themed band without reading text.
        Assert.True(casting.PickerColumns[0].IsEdgeProvider);
        // The row shows the persona, never the service's full Microsoft name or the voice id.
        Assert.Equal("Aria", Row(casting, Aria.VoiceId).DisplayName);
        // The flat rows are the columns' sections in order, so a caller reading either sees one offer.
        Assert.Equal(
            OfferedRows(casting).Select(row => row.VoiceId),
            casting.Rows.Select(row => row.VoiceId));
        // Every section's count states exactly the rows it carries, and the sections together
        // account for every offered row once.
        Assert.All(
            casting.PickerColumns.SelectMany(column => column.Sections),
            section => Assert.Equal(
                section.Rows.Count == 1 ? "1 voice" : $"{section.Rows.Count} voices",
                section.CountText));
        Assert.Equal(
            casting.Rows.Count,
            casting.PickerColumns.SelectMany(column => column.Sections).Sum(section => section.Rows.Count));
    }

    [Fact]
    public async Task An_available_third_provider_contributes_a_column_whose_voices_select_and_preview()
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
        var casting = TestViewModels.Casting(workflow, providers, action => action(), player, TestSettings.Document(workflow.DataRoot));

        // The catalog read goes through the workflow so the screen starts from it without a
        // background warm-up pass: this test is about the user's own preview recording.
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();

        // Registry order is column order, one column per provider, and the third provider's
        // column comes after the two wired ones because it reports itself available.
        Assert.Equal(
            DerivedProviders(providers),
            casting.PickerColumns.Select(column => column.Provider).ToArray());
        Assert.Equal(
            ["Edge", "Phonon", "Third"],
            casting.PickerColumns.Select(column => column.Title).ToArray());
        CastingPickColumnViewModel thirdColumn = casting.PickerColumns.Single(column => column.Provider == "third");
        CastingPickSectionViewModel thirdFemale = thirdColumn.Female;
        CastingPickSectionViewModel thirdMale = thirdColumn.Male;
        Assert.Equal(["female", "male"], thirdColumn.Sections.Select(section => section.GenderWord).ToArray());
        Assert.False(thirdFemale.IsMale);
        Assert.True(thirdMale.IsMale);
        Assert.Contains(thirdFemale.Rows, row => row.VoiceId == "third-female");
        Assert.DoesNotContain(thirdFemale.Rows, row => row.VoiceId == "third-male");
        Assert.Contains(thirdMale.Rows, row => row.VoiceId == "third-male");
        // Every provider other than Edge takes the non-Edge band tint.
        Assert.False(thirdColumn.IsEdgeProvider);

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

        // The filter only narrows what is offered: the row is hidden, the workflow's assignment
        // is untouched, and the title names the voice the expanded filter used to show.
        Assert.DoesNotContain(OfferedRows(casting),
            row => row.VoiceId == "en-AU-NatashaNeural");
        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "de-DE-KatjaNeural");
        Assert.Contains("· holds Katja", casting.PickerTitle, StringComparison.Ordinal);
        Assert.Equal(
            new VoiceReference("edge", "de-DE-KatjaNeural"),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
    }

}
