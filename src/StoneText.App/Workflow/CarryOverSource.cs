namespace StoneText.App.Workflow;

/// <summary>
/// One exported book's cast, read from the metadata document the user picked on the Book screen:
/// the file name the screen shows, the optional source path, and the two arrays a later carry-over
/// step matches. The source is a proposal attached to the live book only; it changes no cast row.
/// </summary>
internal sealed record CarryOverSource(
    string FileName,
    IReadOnlyList<CarriedCharacter> Characters,
    IReadOnlyList<CarriedAssignment> Assignments,
    string? SourcePath = null);

/// <summary>
/// One carried character row: the identity the exported cast was built from, its display name and
/// aliases, the preference it was cast with, how many passages spoke, and the exported dialogue
/// samples when the source document recorded any. Older documents carry no samples member and
/// load with null, which the semantic judge reads as no source samples.
/// </summary>
internal sealed record CarriedCharacter(
    string CharacterId,
    string DisplayName,
    IReadOnlyList<string> Aliases,
    string Preference,
    int PassageCount,
    IReadOnlyList<string>? Samples = null);

/// <summary>
/// One carried voice choice: the role key, the character it was made for when the role names one,
/// the provider-qualified voice, and how the choice was made. A fallback or narrator role carries
/// no character identity.
/// </summary>
internal sealed record CarriedAssignment(
    string Role,
    string? CharacterId,
    string Provider,
    string VoiceId,
    string Provenance);
