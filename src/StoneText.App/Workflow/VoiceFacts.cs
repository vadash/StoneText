using System.Runtime.CompilerServices;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The one join over the voice facts the cast reads together: the provider's availability with
/// its reason, the voice's catalog record, and the provider's two fallback declarations. Cast
/// readiness, the assignment guard, the picker mark, the fallback reservation, and the
/// carry-over drop rule all read this one answer, so no caller pairs a description with a
/// record from a different voice. The three policy questions stay owned by
/// <see cref="ProviderPolicy"/>; this join only assembles them beside the lookup results.
/// </summary>
internal static class VoiceFacts
{
    private static readonly ConditionalWeakTable<TtsCatalogResult, Dictionary<VoiceReference, VoiceCatalogRecord>>
        CatalogIndexes = new();

    internal sealed record VoiceFact(
        bool ProviderAvailable,
        string? AvailabilityReason,
        VoiceCatalogRecord? Record,
        bool MayServeAsFallback,
        bool RequiresFallbackVoices);

    /// <summary>
    /// The joined facts for one voice: the description the registry holds for the voice's
    /// provider, or an available answer when the registry describes no such provider, beside
    /// the catalog's record for the voice and the provider's fallback declarations.
    /// </summary>
    internal static VoiceFact For(
        VoiceReference voice,
        TtsCatalogResult? catalog,
        TtsProviderRegistry providers)
    {
        TtsProviderDescription? description = providers.Description(voice.Provider);
        VoiceCatalogRecord? record = RecordFor(catalog, voice);
        return new VoiceFact(
            description?.Available ?? true,
            description?.AvailabilityReason,
            record,
            ProviderPolicy.MayServeAsFallback(description),
            ProviderPolicy.RequiresFallbackVoices(description));
    }

    /// <summary>
    /// The catalog's record for the voice, or null when the catalog is absent or does not list it.
    /// The first record with the reference wins, matching a linear scan, and the per-catalog index
    /// is built once so repeated lookups do not walk every record.
    /// </summary>
    internal static VoiceCatalogRecord? RecordFor(TtsCatalogResult? catalog, VoiceReference voice)
    {
        if (catalog is null)
            return null;
        Dictionary<VoiceReference, VoiceCatalogRecord> index = CatalogIndexes.GetValue(
            catalog,
            static result =>
            {
                var built = new Dictionary<VoiceReference, VoiceCatalogRecord>();
                foreach (VoiceCatalogRecord record in result.Records)
                    built.TryAdd(record.Reference, record);
                return built;
            });
        return index.TryGetValue(voice, out VoiceCatalogRecord? record) ? record : null;
    }
}
