using StoneText.App.BookProcessing;
using StoneText.App.OmniVoice;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The casting picker offers OmniVoice from the registry like any other provider: one column in
/// registry order, split into a female section above a male section; an unavailable provider keeps
/// its disabled column but no voice. The columns are derived from the registry's captured
/// descriptions, so the test never restates a provider table of its own.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class OmniVoicePickerTests
{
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
            .Build(caseDirectory, "omnivoice-picker.epub"));
        return workflow;
    }

    private static TtsProviderRegistry Registry(OmniVoiceProvider omniVoice) => new(
        ScriptedProviderDescriptions.OfflineCastingProvider(),
        omniVoice);

    /// <summary>The provider columns the registry's captured descriptions imply: one per provider,
    /// in registry order, each with a female and a male section.</summary>
    private static string[] DerivedColumns(TtsProviderRegistry providers) =>
        [.. providers.Descriptions.Select(description => description.ProviderId)];

    [Fact]
    public async Task An_available_omni_voice_provider_offers_two_columns_and_its_voices_are_castable()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-picker-available");
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-picker-available");
        using var omniVoice = new OmniVoiceProvider(fixture.Options());
        TtsProviderRegistry providers = Registry(omniVoice);
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = TestViewModels.Casting(workflow, providers, action => action(), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        TtsCatalogResult catalog = omniVoice.Catalog(CancellationToken.None);

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        Assert.True(providers.Description("omnivoice")!.Available);
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => column.Provider).ToArray());
        CastingPickColumnViewModel column = casting.PickerColumns
            .Single(candidate => candidate.Provider == "omnivoice");
        Assert.Equal(
            ["female", "male"],
            column.Sections.Select(section => section.GenderWord).ToArray());
        CastingPickSectionViewModel female = column.Female;
        CastingPickSectionViewModel male = column.Male;
        Assert.Equal(
            catalog.Records.Where(record => record.Gender == VoiceGender.Female)
                .Select(record => record.Reference.VoiceId).ToArray(),
            female.Rows.Select(row => row.VoiceId).ToArray());
        Assert.Equal(
            catalog.Records.Where(record => record.Gender == VoiceGender.Male)
                .Select(record => record.Reference.VoiceId).ToArray(),
            male.Rows.Select(row => row.VoiceId).ToArray());
        Assert.Equal(
            catalog.Records.Select(record => record.Reference.VoiceId).ToArray(),
            casting.Rows.Where(row => row.Reference.Provider == "omnivoice")
                .Select(row => row.VoiceId).ToArray());

        // An OmniVoice voice assigns like any ordinary provider's voice.
        CastingRowViewModel elowen = casting.Rows.Single(
            row => row.Reference == catalog.Records[0].Reference);
        casting.SelectedRow = elowen;
        CastRole narrator = workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.Narrator);

        Assert.True(elowen.IsCurrentChoice);
        Assert.Equal(
            new CastAssignment(catalog.Records[0].Reference, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(narrator)?.Assignment);
    }

    [Fact]
    public async Task An_unavailable_omni_voice_provider_keeps_one_disabled_column_and_no_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-picker-unavailable");
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-picker-unavailable");
        File.Delete(Path.Combine(fixture.SnapshotDirectory, "model.safetensors"));
        using var omniVoice = new OmniVoiceProvider(fixture.Options());
        TtsProviderRegistry providers = Registry(omniVoice);

        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = TestViewModels.Casting(workflow, providers, action => action(), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        Assert.False(providers.Description("omnivoice")!.Available);
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => column.Provider).ToArray());
        // The unavailable provider keeps its one column so the picker has one fixed shape; the
        // column is disabled, states its reason, and offers a voice in neither section.
        CastingPickColumnViewModel column = Assert.Single(
            casting.PickerColumns, candidate => candidate.Provider == "omnivoice");
        Assert.False(column.IsEnabled);
        Assert.StartsWith("Unavailable: ", column.UnavailableReason, StringComparison.Ordinal);
        Assert.All(column.Sections, section => Assert.Empty(section.Rows));
        Assert.DoesNotContain(casting.Rows, row => row.Reference.Provider == "omnivoice");
    }
}
