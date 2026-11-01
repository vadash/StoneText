using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The casting screen at the ViewModel seam consumes the provider's availability declaration:
/// a provider that cannot run keeps its two disabled columns, offers no voice, and states its
/// reason in the column header; the reason also reaches the user through the catalog notice, a
/// partial catalog read stays visible as one notice while the other providers' fresh rows land,
/// and a held voice of such a provider is not offered at all.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastingProviderAvailabilityTests
{
    private static readonly VoiceReference Aria = new(EdgeProvider.ProviderId, "en-US-AriaNeural");

    private static BookWorkflow ImportedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (_, _, _) => throw new InvalidOperationException("the casting slice never runs the analysis"),
            providers);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "availability.epub");
        workflow.Import(epub);
        return workflow;
    }

    private static void MarshalInline(Action action) => action();

    /// <summary>The columns the registry's captured descriptions imply: female then male, in
    /// registry order, for every provider whether or not it can run.</summary>
    private static (string Provider, VoiceGender Gender)[] DerivedColumns(TtsProviderRegistry providers) =>
        [.. providers.Descriptions
            .SelectMany(description => new (string, VoiceGender)[]
            {
                (description.ProviderId, VoiceGender.Female),
                (description.ProviderId, VoiceGender.Male),
            })];

    private static TtsCatalogResult EdgeCatalog(params string[] voiceIds) => new(
        [.. voiceIds.Select(voiceId => new VoiceCatalogRecord(
            new VoiceReference(EdgeProvider.ProviderId, voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            VoiceGender.Female,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog-1",
            Available: true,
            ProblemReason: null))],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task A_provider_that_cannot_run_offers_no_voice_and_names_its_reason()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-unavailable-offer");
        const string reason = "The Edge worker interpreter is missing: worker/edge/python.exe";
        var edge = new ScriptedProvider(
            EdgeCatalog("en-US-AriaNeural"),
            (TtsSynthesisRequest _, TtsSynthesisSettings _, CancellationToken _) =>
                throw new NotSupportedException("A casting test never synthesizes."),
            ScriptedProviderDescriptions.Edge with { Available = false, AvailabilityReason = reason });
        TtsProviderRegistry registry = new(edge, ScriptedProviderDescriptions.OfflineCastingProvider());
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, registry);
        var casting = new CastingViewModel(workflow, registry, MarshalInline, new ScriptedPreviewPlayer());
        List<string> failures = [];
        casting.RefreshFailed += failures.Add;

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // The unavailable provider is never asked for a catalog and offers no voice. It keeps its
        // two columns so the picker has one fixed shape: both are disabled, carry no rows, and
        // state the provider's own reason.
        Assert.Equal(0, edge.CatalogCalls);
        Assert.Equal(
            DerivedColumns(registry),
            casting.PickerColumns.Select(column => (column.Provider, column.Gender)));
        CastingPickColumnViewModel[] edgeColumns =
            [.. casting.PickerColumns.Where(column => column.Provider == EdgeProvider.ProviderId)];
        Assert.Equal(2, edgeColumns.Length);
        Assert.All(edgeColumns, column =>
        {
            Assert.False(column.IsAvailable);
            Assert.False(column.IsEnabled);
            Assert.Equal("Unavailable: " + reason, column.UnavailableReason);
            Assert.Empty(column.Rows);
        });
        // The provider that can run stays enabled and carries its rows.
        Assert.All(
            casting.PickerColumns.Where(column => column.Provider != EdgeProvider.ProviderId),
            column =>
            {
                Assert.True(column.IsAvailable);
                Assert.True(column.IsEnabled);
                Assert.Equal("", column.UnavailableReason);
                Assert.NotEmpty(column.Rows);
            });
        // The provider that contributed nothing is named in the screen's notice with its own
        // reason, and a catalog still exists, so no dialog is raised.
        Assert.Contains(EdgeProvider.ProviderId, casting.CatalogProblemText, StringComparison.Ordinal);
        Assert.Contains(reason, casting.CatalogProblemText, StringComparison.Ordinal);
        Assert.Empty(failures);
    }

    [Fact]
    public async Task A_partial_catalog_failure_is_visible_and_the_other_providers_fresh_rows_land()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-partial-catalog");
        const string failureMessage = "The voice catalog is unavailable.";
        var edge = new StepCatalogProvider(
            ScriptedProviderDescriptions.Edge,
            () => EdgeCatalog("edge-voice"),
            () => throw new TtsFailedException(failureMessage, TtsFailureKind.WorkerReported),
            () => EdgeCatalog("edge-voice"));
        var offline = new StepCatalogProvider(
            ScriptedProviderDescriptions.Wav,
            () => ScriptedProviderDescriptions.OfflineVoices(("phonon-first", VoiceGender.Female)),
            () => ScriptedProviderDescriptions.OfflineVoices(("phonon-new", VoiceGender.Male)),
            () => ScriptedProviderDescriptions.OfflineVoices(("phonon-new", VoiceGender.Male)));
        TtsProviderRegistry registry = new(edge, offline);
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, registry);
        var casting = new CastingViewModel(workflow, registry, MarshalInline, new ScriptedPreviewPlayer());

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        Assert.Equal("", casting.CatalogProblemText);

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // The failed Edge read is the notice and the offline provider's fresh rows still land.
        Assert.Contains(EdgeProvider.ProviderId, casting.CatalogProblemText, StringComparison.Ordinal);
        Assert.Contains(failureMessage, casting.CatalogProblemText, StringComparison.Ordinal);
        Assert.Contains(casting.Rows, row => row.VoiceId == "phonon-new");

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // Every provider contributed, so the notice clears.
        Assert.Equal("", casting.CatalogProblemText);
    }

    [Fact]
    public async Task A_held_voice_of_a_provider_that_cannot_run_is_not_offered_and_its_reason_still_reaches_the_screen()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-unavailable-held");
        const string reason = "The Edge worker interpreter is missing: worker/edge/python.exe";
        var edge = new ScriptedProvider(
            EdgeCatalog("en-US-AriaNeural"),
            (TtsSynthesisRequest _, TtsSynthesisSettings _, CancellationToken _) =>
                throw new NotSupportedException("A casting test never synthesizes."),
            ScriptedProviderDescriptions.Edge with { Available = false, AvailabilityReason = reason });
        TtsProviderRegistry registry = new(edge, ScriptedProviderDescriptions.OfflineCastingProvider());
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, registry);
        CastRole narrator = workflow.ReadSnapshot().Cast.Roles[0];
        // A recovered cast can hold a voice whose provider this run cannot run. The provider's
        // declaration is the one availability answer, so the voice is not offered at all.
        workflow.ForceAssignment(narrator, Aria);
        var casting = new CastingViewModel(workflow, registry, MarshalInline, new ScriptedPreviewPlayer());

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        // The voice's provider's two columns exist and are disabled, so no row anywhere offers
        // the voice.
        Assert.DoesNotContain(casting.Rows, row => row.Reference == Aria);
        CastingPickColumnViewModel[] edgeColumns =
            [.. casting.PickerColumns.Where(column => column.Provider == EdgeProvider.ProviderId)];
        Assert.Equal(2, edgeColumns.Length);
        Assert.All(edgeColumns, column =>
        {
            Assert.False(column.IsEnabled);
            Assert.Equal("Unavailable: " + reason, column.UnavailableReason);
            Assert.Empty(column.Rows);
        });
        // Its reason still reaches the user through the catalog notice, and the forced assignment
        // is untouched by the screen.
        Assert.Contains(reason, casting.CatalogProblemText, StringComparison.Ordinal);
        Assert.Equal(
            new CastAssignment(Aria, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(narrator)?.Assignment);
    }

    /// <summary>Returns each step's catalog in order and keeps repeating the last one, so a test
    /// scripts failure and recovery without polling call counts.</summary>
    private sealed class StepCatalogProvider(TtsProviderDescription description, params Func<TtsCatalogResult>[] steps) : ITtsProvider
    {
        private int _step;

        public TtsProviderDescription Describe() => description;

        public TtsCatalogResult Catalog(CancellationToken cancellation) => steps[Math.Min(_step++, steps.Length - 1)]();

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("A casting test never synthesizes.");
    }
}
