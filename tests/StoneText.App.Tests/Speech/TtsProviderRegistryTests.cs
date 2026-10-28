using StoneText.App.Edge;
using StoneText.App.Speech;
using Xunit;

namespace StoneText.App.Tests.Speech;

/// <summary>
/// The provider registry seam: one process's providers assembled once, keyed by provider id, and
/// resolved by the id a voice names. No entry is preferred, ordered, or defaulted, so a registry
/// answers only what it was given.
/// </summary>
public sealed class TtsProviderRegistryTests
{
    [Fact]
    public void A_held_provider_resolves_by_its_id()
    {
        var first = new FakeProvider("alpha");
        var second = new FakeProvider("beta");
        var registry = new TtsProviderRegistry(first, second);

        Assert.Same(first, registry.Resolve("alpha"));
        Assert.Same(second, registry.Resolve("beta"));
    }

    [Fact]
    public void An_unknown_id_resolves_to_null()
    {
        var registry = new TtsProviderRegistry(new FakeProvider("alpha"));

        Assert.Null(registry.Resolve("beta"));
    }

    [Fact]
    public void Descriptions_report_each_held_provider_in_assembly_order()
    {
        var first = new FakeProvider("alpha", usableConcurrency: 5);
        var second = new FakeProvider("beta", usableConcurrency: 2);
        var registry = new TtsProviderRegistry(first, second);

        Assert.Equal([first, second], registry.Providers);
        Assert.Equal(["alpha", "beta"], registry.Descriptions.Select(description => description.ProviderId));
        Assert.All(registry.Descriptions, description => Assert.Equal(2000, description.ChunkLimitCharacters));
        // Each description is captured once, when the registry is assembled.
        Assert.Equal(1, first.DescribeCalls);
        Assert.Equal(1, second.DescribeCalls);
    }

    [Fact]
    public void Two_providers_reporting_one_id_are_rejected_with_the_id_in_the_message()
    {
        ArgumentException failure = Assert.Throws<ArgumentException>(
            () => new TtsProviderRegistry(new FakeProvider("alpha"), new FakeProvider("alpha")));

        Assert.Contains("alpha", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_resolves_nothing_and_reports_no_concurrency()
    {
        Assert.Null(TtsProviderRegistry.Empty.Resolve("alpha"));
        Assert.Null(TtsProviderRegistry.Empty.UsableConcurrency);
        Assert.Empty(TtsProviderRegistry.Empty.Providers);
    }

    [Fact]
    public void Usable_concurrency_is_the_smallest_value_a_held_provider_reports()
    {
        var registry = new TtsProviderRegistry(
            new FakeProvider("alpha", usableConcurrency: 2),
            new FakeProvider("beta", usableConcurrency: 5));

        Assert.Equal(2, registry.UsableConcurrency);
    }

    /// <summary>A provider whose id, description, and Describe call count the test controls.</summary>
    private sealed class FakeProvider(string providerId, int usableConcurrency = 2) : ITtsProvider
    {
        private int _describeCalls;

        public int DescribeCalls => Volatile.Read(ref _describeCalls);

        public TtsProviderDescription Describe()
        {
            Interlocked.Increment(ref _describeCalls);
            return new TtsProviderDescription(
                providerId,
                OnlineRequired: true,
                ChunkLimitCharacters: 2000,
                EdgeProvider.NativeFormat,
                UsableConcurrency: usableConcurrency,
                SupportedControls: [],
                Available: true,
                AvailabilityReason: null);
        }

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            new([], providerId + "-revision", DateTimeOffset.UnixEpoch);

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            throw new NotSupportedException("The registry tests never synthesize.");
    }
}
