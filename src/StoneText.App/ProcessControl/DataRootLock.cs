using StoneText.App.Bootstrap;

namespace StoneText.App.ProcessControl;

/// <summary>
/// Lifetime-held exclusive handle on <c>&lt;DATA&gt;/.stonetext.lock</c>. Existence of the file is
/// never a lock record and never authorizes deleting anything; the handle itself is the lock.
/// </summary>
public sealed class DataRootLock : IDisposable
{
    private const int SharingViolationHResult = unchecked((int)0x80070020);

    private readonly FileStream _file;

    private DataRootLock(FileStream file) => _file = file;

    public static DataRootLock Acquire(string dataRoot)
    {
        if (!Directory.Exists(dataRoot))
        {
            if (File.Exists(dataRoot))
                throw new BootstrapFailedException($"Data root is not a folder: {dataRoot}");
            throw new BootstrapFailedException($"Data folder does not exist: {dataRoot}");
        }

        try
        {
            var file = new FileStream(
                Path.Combine(dataRoot, ".stonetext.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            return new DataRootLock(file);
        }
        catch (IOException ex) when (ex.HResult == SharingViolationHResult)
        {
            throw new BootstrapFailedException($"Data folder is already locked by another StoneText instance: {dataRoot}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BootstrapFailedException($"Data folder is not writable: {dataRoot} ({ex.Message})");
        }
    }

    public void Dispose() => _file.Dispose();
}
