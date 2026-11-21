using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace StoneText.App.Persistence;

/// <summary>
/// Crash-durable single-file writes: the bytes land in a temporary sibling, are flushed to disk,
/// and only then is the completed file moved into place, with the parent directory flushed
/// best-effort afterwards. A reader therefore sees the previous complete file or the new complete
/// file, never a half-written one — even when the OS freezes or loses power mid-write. A failed
/// write deletes its temporary file and leaves the final path untouched.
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
            FlushFileToDisk(temp);
            if (overwrite)
                Replace(temp, path);
            else
                MoveNew(temp, path);
            FlushParentDirectory(path);
        }
        catch
        {
            DeleteQuietly(temp);
            throw;
        }
    }

    /// <summary>
    /// Pushes the temporary file's data out of the OS cache before the rename, so a power loss
    /// after the move cannot leave a correctly-sized but zero-filled file behind.
    /// </summary>
    private static void FlushFileToDisk(string temp)
    {
        using FileStream stream = new(temp, FileMode.Open, FileAccess.Write, FileShare.Read);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Best-effort directory flush after the rename, so the rename itself survives a power loss.
    /// A filesystem that refuses it keeps the previous behavior: the data is durable, only the
    /// rename may not be.
    /// </summary>
    private static void FlushParentDirectory(string path)
    {
        try
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(directory))
                return;
            IntPtr handle = CreateFileW(
                directory,
                GenericRead,
                FileShareReadWriteDelete,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics,
                IntPtr.Zero);
            if (handle == InvalidHandleValue)
                return;
            try
            {
                FlushFileBuffers(handle);
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private const uint GenericRead = 0x80000000;
    private const uint FileShareReadWriteDelete = 0x7;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(IntPtr hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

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
