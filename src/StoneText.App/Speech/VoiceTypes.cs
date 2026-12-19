namespace StoneText.App.Speech;

/// <summary>
/// Provider-qualified voice identity. The canonical provider id "edge" plus the service
/// ShortName; display names, accents, and paths are never identity.
/// </summary>
public sealed record VoiceReference(string Provider, string VoiceId);

/// <summary>Metadata gender of a catalog voice; unknown metadata stays unknown.</summary>
public enum VoiceGender
{
    Unknown,

    Male,

    Female,
}

/// <summary>The coarse age bucket of a catalog voice or a character: the known child, young,
/// adult, and elderly buckets, or unknown when nothing evidences one. A child voice is never
/// auto-cast to a non-child character; manual assignment is never eligibility.</summary>
public enum VoiceAge
{
    Unknown,

    Child,

    Young,

    Adult,

    Elderly,
}

/// <summary>
/// The one age-word spelling shared by the checkpoint JSON, the Stage 1 tags, and the custom
/// voice metadata: child, young, adult, elderly, or unknown. Any other surface reads unknown,
/// so an unrecognized word never casts as a known bucket.
/// </summary>
internal static class VoiceAgeText
{
    internal static string Word(VoiceAge age) => age switch
    {
        VoiceAge.Child => "child",
        VoiceAge.Young => "young",
        VoiceAge.Adult => "adult",
        VoiceAge.Elderly => "elderly",
        _ => "unknown",
    };

    internal static VoiceAge Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "child" => VoiceAge.Child,
        "young" => VoiceAge.Young,
        "adult" => VoiceAge.Adult,
        "elderly" => VoiceAge.Elderly,
        _ => VoiceAge.Unknown,
    };
}

/// <summary>Normalized English accent of a catalog voice: en-US→US, en-GB→UK, everything else
/// unknown. Never inferred from names, descriptions, or catalog group names.</summary>
public enum VoiceAccent
{
    Unknown,

    Us,

    Uk,
}

/// <summary>
/// One normalized catalog voice: reference, built-in origin, display name, optional
/// description, metadata gender, normalized accent, provenance/source revision, availability
/// with a problem reason, the provider's multilingual mark, and the coarse age bucket. The
/// multilingual mark comes from the provider's voice-id marker, never from the
/// display name, because a display name is presentation and may change. AccentCode is the raw
/// two-letter code a custom voice carries (FR); it is null for normalized voices whose Accent
/// enum already says everything.
/// </summary>
public sealed record VoiceCatalogRecord(
    VoiceReference Reference,
    bool BuiltIn,
    string DisplayName,
    string? Description,
    VoiceGender Gender,
    VoiceAccent Accent,
    string? SourceRevision,
    bool Available,
    string? ProblemReason,
    bool Multilingual = false,
    string? AccentCode = null,
    VoiceAge Age = VoiceAge.Unknown);
