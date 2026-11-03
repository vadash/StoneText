using StoneText.App.Speech;

namespace StoneText.App.ViewModels;

/// <summary>
/// The one user-facing name of a provider and a cast voice. A role line names the provider, the
/// catalog's display name, and the catalog's metadata gender, never the provider-qualified voice
/// id: the id is identity, and a reader comparing two roles needs the same short label the picker
/// column already shows. A voice the catalog no longer lists keeps its id so the row still names
/// what the workflow holds.
/// </summary>
internal static class VoiceDisplay
{
    /// <summary>The provider's own product name, or a title-cased id for a provider this build does not name.</summary>
    public static string ProviderLabel(string provider) => provider switch
    {
        "edge" => "Edge",
        "phonon" => "Phonon",
        "omnivoice" => "OmniVoice",
        _ => provider.Length == 0
            ? ""
            : $"{char.ToUpperInvariant(provider[0])}{provider[1..]}",
    };

    /// <summary>The compact gender tag the role line prefixes: F, M, or ? when the metadata has no gender.</summary>
    public static string GenderTag(VoiceGender gender) => gender switch
    {
        VoiceGender.Female => "F",
        VoiceGender.Male => "M",
        _ => "?",
    };

    /// <summary>The provider-qualified short name, for example "Phonon-Lena".</summary>
    public static string ProviderVoiceName(VoiceReference voice, VoiceCatalogRecord? record) =>
        $"{ProviderLabel(voice.Provider)}-{record?.DisplayName ?? voice.VoiceId}";

    /// <summary>
    /// The role row's assignment line, for example "[F] Phonon-Lena". The tag is the catalog's
    /// metadata gender, never a guess from the name; a missing catalog row keeps the voice id and
    /// the unknown tag.
    /// </summary>
    public static string AssignmentLabel(VoiceReference voice, VoiceCatalogRecord? record) =>
        $"[{GenderTag(record?.Gender ?? VoiceGender.Unknown)}] {ProviderVoiceName(voice, record)}";
}
