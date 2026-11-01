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
/// The casting picker offers OmniVoice from the registry like any other provider: two columns in
/// registry order, female then male, on its own catalog ground; an unavailable provider keeps its
/// two disabled columns but no voice. The columns are derived from the registry's captured
/// descriptions, so the test never restates a provider table of its own.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class OmniVoicePickerTests
{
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
            .Build(caseDirectory, "omnivoice-picker.epub"));
        return workflow;
    }

    private static TtsProviderRegistry Registry(OmniVoiceProvider omniVoice) => new(
        ScriptedProviderDescriptions.OfflineCastingProvider(),
        omniVoice);

    /// <summary>The columns the registry's captured descriptions imply: female then male, in
    /// registry order, for every provider whether or not it can run.</summary>
    private static (string Provider, VoiceGender Gender)[] DerivedColumns(TtsProviderRegistry providers) =>
        [.. providers.Descriptions
            .SelectMany(description => new (string, VoiceGender)[]
            {
                (description.ProviderId, VoiceGender.Female),
                (description.ProviderId, VoiceGender.Male),
            })];

    [Fact]
    public async Task An_available_omni_voice_provider_offers_two_columns_and_its_voices_are_castable()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-picker-available");
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-picker-available");
        using var omniVoice = new OmniVoiceProvider(fixture.Options());
        TtsProviderRegistry providers = Registry(omniVoice);
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = new CastingViewModel(workflow, providers, action => action(), new ScriptedPreviewPlayer());
        TtsCatalogResult catalog = omniVoice.Catalog(CancellationToken.None);

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        Assert.True(providers.Description("omnivoice")!.Available);
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => (column.Provider, column.Gender)));
        CastingPickColumnViewModel female = casting.PickerColumns
            .Single(column => column.Provider == "omnivoice" && column.Gender == VoiceGender.Female);
        CastingPickColumnViewModel male = casting.PickerColumns
            .Single(column => column.Provider == "omnivoice" && column.Gender == VoiceGender.Male);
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
    public async Task An_unavailable_omni_voice_provider_contributes_no_column_and_no_voice()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("omnivoice-picker-unavailable");
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-picker-unavailable");
        File.Delete(Path.Combine(fixture.SnapshotDirectory, "model.safetensors"));
        using var omniVoice = new OmniVoiceProvider(fixture.Options());
        TtsProviderRegistry providers = Registry(omniVoice);

        BookWorkflow workflow = ImportedWorkflow(caseDirectory, providers);
        var casting = new CastingViewModel(workflow, providers, action => action(), new ScriptedPreviewPlayer());

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        Assert.False(providers.Description("omnivoice")!.Available);
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => (column.Provider, column.Gender)));
        // The unavailable provider keeps its two columns so the picker has one fixed shape, and
        // both are disabled without offering a voice.
        CastingPickColumnViewModel[] omniVoiceColumns =
            [.. casting.PickerColumns.Where(column => column.Provider == "omnivoice")];
        Assert.Equal(2, omniVoiceColumns.Length);
        Assert.All(omniVoiceColumns, column =>
        {
            Assert.False(column.IsEnabled);
            Assert.StartsWith("Unavailable: ", column.UnavailableReason, StringComparison.Ordinal);
            Assert.Empty(column.Rows);
        });
        Assert.DoesNotContain(casting.Rows, row => row.Reference.Provider == "omnivoice");
    }
}
