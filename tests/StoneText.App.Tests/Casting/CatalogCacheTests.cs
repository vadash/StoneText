using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The catalog survives the two boundaries that used to empty the picker: a fresh launch and a
/// fresh import. A completed refresh saves it under the DATA root, the next workflow publishes it
/// before any provider read, and an import clears the cast without touching the catalog.
/// </summary>
[Trait("Tier", "Integration")]
public sealed class CatalogCacheTests
{
    [Fact]
    public void A_new_workflow_starts_from_the_saved_catalog_and_an_import_keeps_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("catalog-cache");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var providers = new TtsProviderRegistry(new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")));
        var first = BookWorkflowFixture.Open(dataRoot, providers: providers);

        first.RefreshCatalog(CancellationToken.None);

        TtsCatalogResult saved = Assert.IsType<TtsCatalogResult>(first.ReadSnapshot().Catalog);
        Assert.True(File.Exists(Path.Combine(dataRoot, "catalog", "voices.json")));
        Assert.Contains(saved.Records, record => record.Reference == new VoiceReference("edge", "en-US-AriaNeural"));

        // A new process starts from the cache before it asks any provider, so the picker has rows
        // on the first frame instead of waiting for the startup read.
        var second = BookWorkflowFixture.Open(dataRoot, providers: providers);
        TtsCatalogResult restored = Assert.IsType<TtsCatalogResult>(second.ReadSnapshot().Catalog);
        Assert.Equal(
            saved.Records.Select(record => record.Reference),
            restored.Records.Select(record => record.Reference));

        // Importing a new book clears the cast, never the catalog: a voice list describes the
        // providers, so the picker keeps its rows while the new analysis lands.
        second.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "cache.epub"));

        Assert.Equal(
            restored.Records.Select(record => record.Reference),
            second.ReadSnapshot().Catalog!.Records.Select(record => record.Reference));
    }
}
