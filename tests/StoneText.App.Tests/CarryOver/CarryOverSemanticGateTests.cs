using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

public sealed class CarryOverSemanticGateTests
{
    private static readonly VoiceReference Lena = new("edge", "en-US-LenaNeural");

    [Fact]
    public async Task Semantic_check_is_unavailable_while_an_analysis_is_in_flight()
    {
        BookWorkflow workflow = AliasWorkflow(WorkPaths.NewCaseDirectory("carryover-gate-analysis"));
        bool invoked = false;
        MainWindowViewModel model = Model(workflow, () => invoked = true);
        Assert.True(model.CheckUncertainCarryOverCommand.CanExecute(null));
        using BookState.RunScope run = workflow.BeginAnalysisRun();

        Assert.False(model.CheckUncertainCarryOverCommand.CanExecute(null));
        await model.CheckUncertainCarryOverAsync();

        Assert.False(invoked);
    }

    [Fact]
    public async Task Semantic_check_is_unavailable_while_an_import_is_in_progress()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-gate-import");
        var importer = new BlockingImporter();
        BookWorkflow workflow = AliasWorkflow(caseDirectory, importer);
        bool invoked = false;
        MainWindowViewModel model = Model(workflow, () => invoked = true);
        Assert.True(model.CheckUncertainCarryOverCommand.CanExecute(null));
        importer.BlockNext = true;

        Task importing = model.ImportPathAsync(Path.Combine(caseDirectory, "book.epub"));
        try
        {
            importer.WaitEntered();
            Assert.False(model.CheckUncertainCarryOverCommand.CanExecute(null));
            await model.CheckUncertainCarryOverAsync();
            Assert.False(invoked);
        }
        finally
        {
            importer.Release();
            await importing;
        }
    }

    private static MainWindowViewModel Model(BookWorkflow workflow, Action onMatched) => new(
        workflow,
        TtsProviderRegistry.Empty,
        action => action(),
        TestSettings.For(workflow.DataRoot),
        new ScriptedPreviewPlayer(),
        TestSettings.Document(workflow.DataRoot),
        llmEntryCount: () => 1,
        semanticMatcher: (review, _) =>
        {
            onMatched();
            return Task.FromResult<IReadOnlyList<CarryOverSemanticMatch>>(
                review.Candidates
                    .Where(candidate => candidate.SemanticEligible)
                    .Select(candidate => new CarryOverSemanticMatch(
                        candidate.CharacterId,
                        candidate.SourceCharacterId,
                        CarryOverSemanticDecision.Match,
                        CarryOverSemanticConfidence.High,
                        "Same distinctive alias."))
                    .ToArray());
        });

    private static BookWorkflow AliasWorkflow(string caseDirectory, ICalibreImporter? importer = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Huck said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        AnalysisResult analysis = AnalysisResult.FromJson(
            """{"characters":[{"character_id":"2","display_name":"Huckleberry","passage_count":100,"aliases":["Huck"],"spans":[]}]}""",
            "inline");
        TtsCatalogResult catalog = new(
            [new VoiceCatalogRecord(Lena, true, "Lena", null, VoiceGender.Male, VoiceAccent.Us, "revision", true, null)],
            "revision",
            DateTimeOffset.UnixEpoch);
        var workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            analyzeRun: (_, _, _, _) => analysis,
            providers: ScriptedProviderDescriptions.CastingRegistry(new ScriptedProvider(catalog, NoSynthesis)),
            importerFactory: importer is null ? null : () => importer);
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AttachCarryOver(
            workflow.ReadSnapshot().Import!.ConversionId,
            new CarryOverSource(
                "previous.json",
                [new CarriedCharacter("source-2", "Finn", ["Huck"], "", 100)],
                [new CarriedAssignment("source-2", "source-2", Lena.Provider, Lena.VoiceId, "manual")]));
        workflow.Analyze();
        return workflow;
    }

    private sealed class BlockingImporter : ICalibreImporter
    {
        private readonly TestEpubCalibreImporter _inner = new();
        private readonly ManualResetEventSlim _entered = new(false);
        private readonly ManualResetEventSlim _release = new(false);

        internal bool BlockNext { get; set; }

        internal void WaitEntered() => Assert.True(_entered.Wait(TimeSpan.FromSeconds(30)));

        internal void Release() => _release.Set();

        public CalibreImportResult Import(
            string epubPath,
            string workDirectory,
            CancellationToken cancellationToken = default)
        {
            if (BlockNext)
            {
                _entered.Set();
                Assert.True(_release.Wait(TimeSpan.FromSeconds(30), cancellationToken));
            }
            return _inner.Import(epubPath, workDirectory, cancellationToken);
        }
    }

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A semantic carry-over gate test never synthesizes.");
}
