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
    string? PackageId = null);

/// <summary>One committed voice package: its folder, its metadata file, and its pool audio in clip order.</summary>
internal sealed record VoicePackageSaveResult(
    string PackageDirectory,
    string MetadataPath,
    IReadOnlyList<string> ClipFiles);

/// <summary>One voice save refusal with the user-visible line slice 2 shows; never a dialog.</summary>
internal sealed class VoicePackageSaveException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>One pool clip as voice.json records it: review order, source window, verbatim transcript, golden flag, and file.</summary>
internal sealed record VoicePackageClipMetadata(
    int Index,
    double Start,
    double Duration,
    string Transcript,
    bool Golden,
    string File);

/// <summary>
/// One voice package's descriptive metadata: frozen folder identity, provider, display fields,
/// and the kept clips. BuiltIn stays false because packages live under the data root.
/// </summary>
internal sealed record VoicePackageMetadata(
    int SchemaVersion,
    string Id,
    string Provider,
    string Name,
    VoiceGender Gender,
    VoiceAccent Accent,
    string Note,
    bool BuiltIn,
    IReadOnlyList<VoicePackageClipMetadata> Clips);
