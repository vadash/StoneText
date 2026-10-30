using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The frozen synthesis identity: every participating provider's section carries that provider's
/// own device mode and runtime revision, and the audio-difference check names a changed device or
/// runtime variant with both values.
/// </summary>
public sealed class SynthesisIdentityTests
{
    [Fact]
    public void Capture_records_each_providers_own_device_and_runtime_revision()
    {
        TtsProviderRegistry providers = Registry(
            ScriptedProviderDescriptions.Edge, ScriptedProviderDescriptions.Wav);
        var revisions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ScriptedProviderDescriptions.WavProviderId] = "catalog-package-phonon",
        };

        SynthesisIdentity identity = SynthesisIdentity.Capture(
            revisions,
            providers,
            [ScriptedProviderDescriptions.WavProviderId, ScriptedProviderDescriptions.Edge.ProviderId]);

        Assert.Equal(
            [ScriptedProviderDescriptions.Edge.ProviderId, ScriptedProviderDescriptions.WavProviderId],
            identity.Providers.Select(section => section.ProviderId).ToArray());
        SynthesisProviderIdentity edge = identity.Providers[0];
        Assert.Null(edge.Device);
        Assert.Equal(ScriptedProviderDescriptions.EdgeRuntimeRevision, edge.RuntimeRevision);
        Assert.Equal(SynthesisIdentity.UnpublishedRevision, edge.PackageRevision);
        SynthesisProviderIdentity offline = identity.Providers[1];
        Assert.Equal(ScriptedProviderDescriptions.OfflineDevice, offline.Device);
        Assert.Equal(ScriptedProviderDescriptions.OfflineRuntimeRevision, offline.RuntimeRevision);
        Assert.Equal("catalog-package-phonon", offline.PackageRevision);
    }

    [Fact]
    public void A_changed_device_names_the_field_and_both_values()
    {
        SynthesisIdentity frozen = Captured(ScriptedProviderDescriptions.Wav);
        SynthesisIdentity current = Captured(ScriptedProviderDescriptions.Wav with { Device = "cuda" });

        (string Field, string Expected, string Actual)? difference = current.AudioDifference(frozen);

        Assert.NotNull(difference);
        Assert.Equal(("device", "cpu", "cuda"), difference.Value);
    }

    [Fact]
    public void A_changed_runtime_revision_names_the_field_and_both_values()
    {
        SynthesisIdentity frozen = Captured(ScriptedProviderDescriptions.Wav);
        SynthesisIdentity current = Captured(
            ScriptedProviderDescriptions.Wav with { RuntimeRevision = "sha256:changed" });

        (string Field, string Expected, string Actual)? difference = current.AudioDifference(frozen);

        Assert.NotNull(difference);
        Assert.Equal(
            ("runtime_revision", ScriptedProviderDescriptions.OfflineRuntimeRevision, "sha256:changed"),
            difference.Value);
    }

    private static SynthesisIdentity Captured(TtsProviderDescription description) =>
        SynthesisIdentity.Capture(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [description.ProviderId] = "catalog-package",
            },
            Registry(description),
            [description.ProviderId]);

    private static TtsProviderRegistry Registry(params TtsProviderDescription[] descriptions) =>
        new([.. descriptions.Select(description => new FixedProvider(description))]);

    /// <summary>A provider that only answers with its fixed description; a capture never reads a
    /// catalog or synthesizes.</summary>
    private sealed class FixedProvider(TtsProviderDescription description) : ITtsProvider
    {
        public TtsProviderDescription Describe() => description;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            throw new NotSupportedException("A capture never reads the catalog.");

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request,
            TtsSynthesisSettings settings,
            CancellationToken cancellation) =>
            throw new NotSupportedException("A capture never synthesizes.");
    }
}
