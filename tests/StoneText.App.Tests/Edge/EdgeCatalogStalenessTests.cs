using StoneText.App.Edge;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Edge;

/// <summary>
/// Catalog outage handling: a refresh failure is a visible typed failure carrying the provider
/// id and the native reason, and the last-successful catalog carries the caller-side stale
/// state without changing any record.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class EdgeCatalogStalenessTests
{
    [Fact]
    public void Catalog_outage_is_a_visible_typed_failure()
    {
        var provider = new EdgeProvider(EdgeCatalogTests.Options("catalog-outage"));
        EdgeFailedException failure = Assert.Throws<EdgeFailedException>(
            () => provider.Catalog(CancellationToken.None));

        Assert.Equal(EdgeFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Equal("edge", failure.ProviderId);
        Assert.Contains("voice list endpoint was unreachable", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Stale_marking_keeps_records_and_does_not_establish_availability()
    {
        var provider = new EdgeProvider(EdgeCatalogTests.Options("catalog-ok"));
        EdgeCatalogResult fresh = provider.Catalog(CancellationToken.None);
        Assert.False(fresh.IsStale);

        EdgeCatalogResult stale = fresh.AsStale();
        Assert.True(stale.IsStale);
        Assert.Equal(fresh.Records, stale.Records);
        Assert.Equal(fresh.SourceRevision, stale.SourceRevision);
        Assert.Equal(fresh.RetrievedAt, stale.RetrievedAt);
        // Staleness changes no record: availability statements stay exactly as retrieved, and
        // a stale catalog never certifies the online service.
        Assert.All(stale.Records, record => Assert.Equal("edge", record.Reference.Provider));
    }
}
