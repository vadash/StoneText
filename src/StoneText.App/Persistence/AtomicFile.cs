using System.Security.Cryptography;

namespace StoneText.App.Persistence;

/// <summary>
/// Atomic single-file writes: the bytes land in a temporary sibling and only a completed file is
/// moved into place, so a reader never sees a half-written checkpoint. A failed write deletes
/// its temporary file and leaves the final path untouched.
/// </summary>
internal static class AtomicFile
{
    /// <summary>A collision-free temporary path beside the final one, so the move stays on one volume.</summary>
    public static string TemporarySibling(string path) => $"{path}.{Guid.NewGuid():N}.tmp";

    /// <summary>Moves a completed temporary file into a path that must not exist yet.</summary>
    public static void MoveNew(string temp, string final) => File.Move(temp, final);

    /// <summary>Moves a completed temporary file over a previous final file.</summary>
    public static void Replace(string temp, string final) => File.Move(temp, final, overwrite: true);

    public static void WriteAllBytesAtomic(string path, byte[] bytes, bool overwrite)
    {
        string temp = TemporarySibling(path);
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (overwrite)
                Replace(temp, path);
            else
                MoveNew(temp, path);
        }
        catch
        {
            DeleteQuietly(temp);
            throw;
        }
    }

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Sha256HexOfFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>A delete that never masks the failure a caller is already reporting.</summary>
    public static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
