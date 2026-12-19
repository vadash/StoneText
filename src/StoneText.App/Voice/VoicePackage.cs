using System.Text.Json.Serialization;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>One kept review row the save encodes: its order, source window, verbatim transcript,
/// golden flag, and, for a slice-B save, the ordered pieces it assembles. Slice C cuts each piece
/// from the merged source and joins them with 300 ms silence between neighbours plus a 300 ms
/// lead-in and lead-out; Start and Duration are the summary of that assembly.</summary>
internal sealed record VoicePackageClip(
    int Index,
    double Start,
    double Duration,
    string Transcript,
    bool IsGolden,
    IReadOnlyList<VoicePiece>? Pieces = null);
/// <summary>
/// One voice save: the held chapter source, the kept rows, the voice identity fields, the
/// provider id, and the per-provider area directory the one package folder lands in. The folder
/// slug is derived from the name on the first save; pass that slug back as PackageId so a
/// rename replaces the content in the same folder instead of opening a new one.
/// </summary>
internal sealed record VoicePackageRequest(
    string SourcePath,
    IReadOnlyList<VoicePackageClip> KeptClips,
    string Name,
    VoiceGender Gender,
    VoiceAccent Accent,
    string Note,
    string Provider,
    string DestinationRoot,
    string? PackageId = null,
    string? AccentCode = null);

/// <summary>One committed voice package: its folder, its metadata file, its pool audio in clip order,
/// the provider identity the config note seeds under, and a non-silent save warning the Voice
/// screen shows inline (for example an unmeasured golden loudness); null when the save was clean.</summary>
internal sealed record VoicePackageSaveResult(
    string PackageDirectory,
    string MetadataPath,
    IReadOnlyList<string> ClipFiles,
    string Provider,
    string? CatalogVoiceId = null,
    string? Warning = null);

/// <summary>One voice save refusal with the user-visible line slice 2 shows; never a dialog.</summary>
internal sealed class VoicePackageSaveException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>One filesystem clip and its same-stem transcript sidecar.</summary>
internal sealed record VoicePackageFolderClip(
    string? WavPath,
    string TranscriptPath,
    string? Transcript,
    double? DurationSeconds,
    string? ProblemReason)
{
    public bool IsUsable =>
        WavPath is not null
        && !string.IsNullOrWhiteSpace(Transcript)
        && DurationSeconds > 0
        && ProblemReason is null;
}

/// <summary>One folder read, including damage that later editing can repair or remove.</summary>
internal sealed record VoicePackageReadResult(
    VoicePackageMetadata? Metadata,
    byte[]? MetadataBytes,
    IReadOnlyList<VoicePackageFolderClip> Clips,
    string? MetadataProblem);

/// <summary>
/// Schema 2 descriptive metadata. The folder name supplies voice identity. AccentCode is the raw
/// two-letter code a custom voice carries (FR); it is null when the accent is one of the
/// OmniVoice enum words (us, uk), which the Accent field alone describes. It is ignored by the
/// stock enum serialization so only the accent codec writes it. GoldenClip is the saved reference
/// clip filename that synthesis pins on the normal attempt; older packages leave it null and fall
/// back to the first usable clip.
/// </summary>
internal sealed record VoicePackageMetadata(
    int SchemaVersion,
    string Provider,
    string Name,
    VoiceGender Gender,
    VoiceAccent Accent,
    string Note,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AccentCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GoldenClip = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Age = null);
