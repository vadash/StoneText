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
/// with a problem reason, and the provider's multilingual mark. There is no age field by
/// contract. The multilingual mark comes from the provider's voice-id marker, never from the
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
    string? AccentCode = null);
