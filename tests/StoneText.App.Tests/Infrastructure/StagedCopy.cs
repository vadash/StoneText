namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// Content-aware staging for fixture files and trees: a file is copied only when the staged
/// copy is missing or differs from its source, and each copy inherits the source's
/// last-write time. A source change always rewrites the source mtime (a save, a rebuilt
/// worker bundle), so equal length plus equal last-write time identifies an already-staged
/// file without hashing it. Unchanged files keep their mtimes, which keeps MSBuild and
/// CPython from redoing cached work and makes an unchanged run copy nothing.
/// </summary>
internal static class StagedCopy
{
    public static void CopyFile(string source, string destination)
    {
        var sourceInfo = new FileInfo(source);
        var destinationInfo = new FileInfo(destination);
        if (destinationInfo.Exists
            && sourceInfo.Length == destinationInfo.Length
            && sourceInfo.LastWriteTimeUtc == destinationInfo.LastWriteTimeUtc)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, overwrite: true);
        // File.Copy carries the source's write time, but staging it explicitly keeps the
        // comparison above valid regardless of the copy implementation.
        File.SetLastWriteTimeUtc(destination, sourceInfo.LastWriteTimeUtc);
    }

    /// <summary>Mirrors a source tree into the staged target, deleting stale staged files.</summary>
    public static void SyncTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        string[] sourceFiles = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        foreach (string sourceFile in sourceFiles)
            CopyFile(sourceFile, sourceFile.Replace(source, target, StringComparison.Ordinal));

        var stagedSources = sourceFiles
            .Select(file => file.Replace(source, target, StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Leave __pycache__ alone: it is CPython's bytecode cache, never bundle content.
        // Deleting it forces a full recompile on every run even though the .py sources are
        // unchanged and their mtimes are preserved, which is exactly what the cache keys on.
        string pycacheMarker = $"{Path.DirectorySeparatorChar}__pycache__{Path.DirectorySeparatorChar}";
        foreach (string stagedFile in Directory.GetFiles(target, "*", SearchOption.AllDirectories))
            if (!stagedSources.Contains(stagedFile)
                && !stagedFile.Contains(pycacheMarker, StringComparison.Ordinal))
                File.Delete(stagedFile);
    }
}
