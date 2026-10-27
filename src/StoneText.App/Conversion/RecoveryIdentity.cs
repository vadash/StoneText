using System.Text.Json;
using StoneText.App.BookProcessing;
using StoneText.App.Edge;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
namespace StoneText.App.Conversion;

/// <summary>
/// The self-consistency checks shared by the pair reader and the marker reader: the phase and
/// finalization record a document must carry, the one book folder its recorded paths name, and
/// the relative-path shape a recorded path must take.
/// </summary>
internal static class RecoveryIdentity
{
    internal static bool IsValidPhase(string phase) =>
        string.Equals(phase, ConversionRecoveryLedger.TtsPhase, StringComparison.Ordinal)
        || string.Equals(phase, ConversionRecoveryLedger.ExportPhase, StringComparison.Ordinal)
        || string.Equals(phase, ConversionRecoveryLedger.FinalizePhase, StringComparison.Ordinal);

    /// <summary>
    /// A finalization record is trustworthy only when it agrees with itself and with the frozen
    /// identity: the completion flag follows from the two copy flags, the content hash is present,
    /// cleanup is still recorded as pending, and the recorded paths are the canonical ones derived
    /// from the book folder. The pair path and the marker path share this one check; the pair
    /// passes the folder derived from the snapshot's stem and id, the marker the folder its own
    /// recorded paths must canonically name. A pair may still be finalize-pending, so requiring
    /// both copies here belongs to the marker reader alone.
    /// </summary>
    internal static bool IsValidFinalization(string folderName, RecoveryFinalization finalization)
    {
        if (string.IsNullOrEmpty(finalization.ContentSha256)
            || !finalization.CleanupPending
            || finalization.FinalizeComplete != (finalization.AudioCopyCommitted && finalization.ParentCopyCommitted))
        {
            return false;
        }

        return string.Equals(
                NormalizeRelative(finalization.AudioMetadataPath),
                BookOutput.RelativeAudioMetadataPath(folderName),
                StringComparison.Ordinal)
            && string.Equals(
                NormalizeRelative(finalization.ParentMetadataPath),
                BookOutput.RelativeParentMetadataPath(folderName),
                StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads the one book folder a marker's two recorded metadata paths agree on, or null when
    /// either path escapes the DATA root, is not the canonical shape for that folder, or names a
    /// folder that the conversion id does not own. Without a snapshot this is the whole identity
    /// proof, so an unowned folder is refused rather than cleaned.
    /// </summary>
    internal static string? MarkerFolder(RecoveryFinalization finalization, string conversionId)
    {
        string? audio = NormalizeRelative(finalization.AudioMetadataPath);
        string? parent = NormalizeRelative(finalization.ParentMetadataPath);
        if (audio is null || parent is null
            || !audio.StartsWith(BookOutput.RootFolderName + "/", StringComparison.Ordinal))
        {
            return null;
        }

        string[] audioSegments = audio.Split('/');
        if (audioSegments.Length != 3)
            return null;
        string folderName = audioSegments[1];
        if (!string.Equals(audio, BookOutput.RelativeAudioMetadataPath(folderName), StringComparison.Ordinal)
            || !string.Equals(parent, BookOutput.RelativeParentMetadataPath(folderName), StringComparison.Ordinal))
        {
            return null;
        }

        string suffix = "--" + conversionId;
        if (!folderName.EndsWith(suffix, StringComparison.Ordinal) || folderName.Length == suffix.Length)
            return null;
        string stem = folderName[..^suffix.Length];
        try
        {
            return string.Equals(BookOutput.FolderName(stem, conversionId), folderName, StringComparison.Ordinal)
                ? folderName
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A record path stays usable only when it is relative, contains no <c>..</c> segment, and
    /// uses the one <c>/</c> separator the record format is written with. Rooted and escaping
    /// paths are refused outright instead of being reinterpreted.
    /// </summary>
    internal static string? NormalizeRelative(string path)
    {
        if (string.IsNullOrEmpty(path)
            || Path.IsPathRooted(path)
            || path.Split('/', '\\').Any(segment => segment == ".."))
        {
            return null;
        }
        return path.Replace('\\', '/');
    }
}
