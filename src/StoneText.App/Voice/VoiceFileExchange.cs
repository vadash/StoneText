using System.IO.Compression;
using System.Text.Json;
using StoneText.App.Persistence;

namespace StoneText.App.Voice;

/// <summary>
/// One voice file between data roots: export zips a package folder's contents, import restores
/// them under the receiving area by the metadata id. The area folder name is the provider the
/// restored voice must declare, so a file for another provider never lands as a working voice.
/// Import validates in a staging folder and moves only on success, so a bad file imports nothing
/// and leaves siblings untouched. Every failure names the picked path first, so slice 2 shows it
/// on the in-window line.
/// </summary>
internal static class VoiceFileExchange
{
    /// <summary>The one file extension the voice pickers offer.</summary>
    public const string FileExtension = ".stonevoice";

    /// <summary>The save/open picker filter slice 2 wires to the voice file buttons.</summary>
    public const string FileFilter = "StoneText voices (*.stonevoice)|*.stonevoice|All files (*.*)|*.*";

    public static void Export(string packageDirectory, string exportPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);
        try
        {
            if (!Directory.Exists(packageDirectory))
                throw new VoicePackageSaveException(
                    $"{exportPath}: the voice package is missing ({packageDirectory}).");
            if (!File.Exists(Path.Combine(packageDirectory, "voice.json")))
                throw new VoicePackageSaveException(
                    $"{exportPath}: the voice package has no readable voice.json ({packageDirectory}).");
            byte[] bytes = ZipContents(packageDirectory);
            try
            {
                AtomicFile.WriteAllBytesAtomic(exportPath, bytes, overwrite: true);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                throw new VoicePackageSaveException(
                    $"{exportPath}: the voice file could not be written ({failure.Message}).", failure);
            }
        }
        catch (VoicePackageSaveException)
        {
            throw;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new VoicePackageSaveException(
                $"{exportPath}: the voice package could not be read ({failure.Message}).", failure);
        }
    }

    /// <summary>Restores one voice file under the area root by its metadata id; the returned path is the restored package folder.</summary>
    public static string Import(string importPath, string areaRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(areaRoot);
        try
        {
            Directory.CreateDirectory(areaRoot);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new VoicePackageSaveException(
                $"{importPath}: the voice area could not be prepared ({failure.Message}).", failure);
        }
        string areaFull = Path.GetFullPath(areaRoot);
        string staging = Path.Combine(areaFull, ".voice-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            Extract(importPath, staging);
            string expectedProvider = Path.GetFileName(
                areaFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string id = Validate(importPath, staging, expectedProvider);
            string target = Path.Combine(areaFull, id);
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            Directory.Move(staging, target);
            return target;
        }
        catch (VoicePackageSaveException)
        {
            DeleteDirectoryQuietly(staging);
            throw;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            DeleteDirectoryQuietly(staging);
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package could not be restored ({failure.Message}).", failure);
        }
    }

    private static byte[] ZipContents(string packageDirectory)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string file in Directory.GetFiles(packageDirectory))
            {
                ZipArchiveEntry entry = zip.CreateEntry(Path.GetFileName(file), CompressionLevel.Optimal);
                using Stream destination = entry.Open();
                using FileStream source = File.OpenRead(file);
                source.CopyTo(destination);
            }
        }
        return buffer.ToArray();
    }

    private static void Extract(string importPath, string staging)
    {
        Directory.CreateDirectory(staging);
        string stagingPrefix =
            staging.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using FileStream source = File.Open(importPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(source, ZipArchiveMode.Read);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string? name = FlatEntryName(importPath, entry.FullName);
                if (name is null)
                    continue;
                if (!seen.Add(name))
                    throw new VoicePackageSaveException(
                        $"{importPath}: the voice file holds a duplicate entry: {name}.");
                string destination = Path.GetFullPath(Path.Combine(staging, name));
                if (!destination.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new VoicePackageSaveException(
                        $"{importPath}: the voice file holds an unsafe archive path: {entry.FullName}.");
                entry.ExtractToFile(destination, overwrite: false);
            }
        }
        catch (VoicePackageSaveException)
        {
            throw;
        }
        catch (InvalidDataException failure)
        {
            throw new VoicePackageSaveException(
                $"{importPath}: the file is not a voice package ({failure.Message}).", failure);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new VoicePackageSaveException(
                $"{importPath}: the voice file could not be read ({failure.Message}).", failure);
        }
    }

    private static string? FlatEntryName(string importPath, string entryName)
    {
        string normalized = entryName.Replace('\\', '/');
        if (normalized.Contains(':'))
            throw new VoicePackageSaveException(
                $"{importPath}: the voice file holds an unsafe archive path: {entryName}.");
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return null;
        if (segments.Length != 1 || !IsSafeFolderName(segments[0]))
            throw new VoicePackageSaveException(
                $"{importPath}: the voice file holds an unsafe archive path: {entryName}.");
        if (entryName.EndsWith('/') || entryName.EndsWith('\\'))
            return null;
        return segments[0];
    }

    private static string Validate(string importPath, string staging, string expectedProvider)
    {
        string metadataPath = Path.Combine(staging, "voice.json");
        if (!File.Exists(metadataPath))
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has no voice.json, so nothing was imported.");
        byte[] bytes = File.ReadAllBytes(metadataPath);
        JsonElement root;
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            root = document.RootElement.Clone();
        }
        catch (JsonException failure)
        {
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has malformed voice.json ({failure.Message}), so nothing was imported.",
                failure);
        }
        if (root.ValueKind != JsonValueKind.Object)
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has malformed voice.json: the root is not an object, so nothing was imported.");
        if (!TryInt(root, "schema_version", out int schema) || schema != 1)
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has malformed voice.json: schema_version must be 1, so nothing was imported.");
        string? id = OptionalString(root, "id");
        if (string.IsNullOrWhiteSpace(id))
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has malformed voice.json: id is missing, so nothing was imported.");
        if (!IsSafeFolderName(id))
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package names an unsafe voice id '{id}', so nothing was imported.");
        string? provider = OptionalString(root, "provider");
        bool providerMatches = string.IsNullOrEmpty(expectedProvider)
            ? !string.IsNullOrWhiteSpace(provider)
            : string.Equals(provider, expectedProvider, StringComparison.Ordinal);
        if (!providerMatches)
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has malformed voice.json: provider '{provider ?? ""}' does not match '{expectedProvider}', so nothing was imported.");
        if (string.IsNullOrWhiteSpace(OptionalString(root, "name")))
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has malformed voice.json: name is missing, so nothing was imported.");
        if (!root.TryGetProperty("clips", out JsonElement clips)
            || clips.ValueKind != JsonValueKind.Array
            || clips.GetArrayLength() == 0)
            throw new VoicePackageSaveException(
                $"{importPath}: the voice package has no pool clips, so nothing was imported.");
        string stagingPrefix =
            staging.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        foreach (JsonElement clip in clips.EnumerateArray())
        {
            if (clip.ValueKind != JsonValueKind.Object
                || !IsNonEmptyString(clip, "file", out string? file)
                || !IsNonEmptyString(clip, "transcript", out _))
                throw new VoicePackageSaveException(
                    $"{importPath}: the voice package has a clip entry without its audio file or transcript, so nothing was imported.");
            if (file is null || !IsSafeFolderName(file))
                throw new VoicePackageSaveException(
                    $"{importPath}: the voice package names an unsafe clip file '{file}', so nothing was imported.");
            string audioFull = Path.GetFullPath(Path.Combine(staging, file));
            if (!audioFull.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                throw new VoicePackageSaveException(
                    $"{importPath}: the voice package names an unsafe clip file '{file}', so nothing was imported.");
            if (!File.Exists(audioFull))
                throw new VoicePackageSaveException(
                    $"{importPath}: the voice package is missing pool audio '{file}', so nothing was imported.");
            string? sidecar = Path.ChangeExtension(file, ".txt");
            if (string.IsNullOrWhiteSpace(sidecar) || !IsSafeFolderName(sidecar))
                throw new VoicePackageSaveException(
                    $"{importPath}: the voice package names an unsafe clip file '{sidecar ?? file}', so nothing was imported.");
            string sidecarFull = Path.GetFullPath(Path.Combine(staging, sidecar));
            if (!sidecarFull.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
                throw new VoicePackageSaveException(
                    $"{importPath}: the voice package names an unsafe clip file '{sidecar}', so nothing was imported.");
            if (!File.Exists(sidecarFull))
                throw new VoicePackageSaveException(
                    $"{importPath}: the voice package is missing the transcript '{sidecar}', so nothing was imported.");
        }
        return id;
    }

    private static bool IsSafeFolderName(string name) =>
        name.Length > 0
        && name is not "." and not ".."
        && name.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0
        && !name.Contains(':')
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static string? OptionalString(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool IsNonEmptyString(JsonElement element, string property, out string? value)
    {
        value = OptionalString(element, property);
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool TryInt(JsonElement root, string property, out int value)
    {
        value = 0;
        return root.TryGetProperty(property, out JsonElement element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }

    private static void DeleteDirectoryQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
        }
    }
}
