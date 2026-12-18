using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Voice;

namespace StoneText.App.Phonon;

/// <summary>One Phonon custom voice folder read: its folder name, internal voice ID, source tensor
/// path, parsed metadata, and the problem that keeps it from casting, if any. A damaged folder
/// stays listed with its reason rather than disappearing, and its identity is still known whenever
/// the tensor could name it.</summary>
internal sealed record PhononCustomVoiceFolder(
    string FolderName,
    string? VoiceId,
    string? AssetPath,
    VoicePackageMetadata? Metadata,
    string? ProblemReason)
{
    public bool IsUsable => ProblemReason is null;
}

/// <summary>The staged custom catalog ptts reads: the derived directory, the rows the provider
/// merges after the built-in ones (valid and unavailable), and each castable ID's staged tensor
/// path.</summary>
internal sealed record PhononCustomVoiceStage(
    string CatalogDirectory,
    IReadOnlyList<VoiceCatalogRecord> Records,
    IReadOnlyDictionary<string, string> StagedAssets);

/// <summary>
/// Reads the Phonon custom voice area folders and stages a ptts-readable catalog under the derived
/// catalog root. A folder holds schema-2 voice.json and exactly one safetensors; the internal voice
/// ID is the tensor basename without its extension and <c>@epoch</c>, so replacing the tensor keeps
/// the identity and the folder name is presentation. Tensors are copied, never parsed: ptts owns
/// their validation, and ptts reads only paths inside its catalog, which is why the copy exists at
/// all. Refresh copies each valid tensor only when the staged copy is missing or stale (write time
/// and length, never a hash), rewrites the JSONL only when its content changes, and holds one lock
/// so a refresh never races a synthesis that reads the stage. Folders that share one internal ID
/// are all unavailable until the user removes all but one: the ID is the identity, so no folder
/// order may pick a winner.
/// </summary>
internal sealed class PhononCustomVoiceCatalog
{
    private readonly object _gate = new();
    private readonly string _areaRoot;
    private readonly string _stageRoot;
    private string? _readStamp;
    private List<PhononCustomVoiceFolder>? _readFolders;
    private string? _stageStamp;
    private string? _stageSourceRevision;
    private PhononCustomVoiceStage? _stage;

    public PhononCustomVoiceCatalog(string areaRoot, string stageRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(areaRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(stageRoot);
        _areaRoot = areaRoot;
        _stageRoot = stageRoot;
    }

    /// <summary>Every folder under the area, in ordinal order, each with its problem or null.</summary>
    public IReadOnlyList<PhononCustomVoiceFolder> Read()
    {
        lock (_gate)
        {
            string? stamp = TryAreaStamp();
            if (stamp is not null && stamp == _readStamp && _readFolders is not null)
                return _readFolders;
            List<PhononCustomVoiceFolder> folders = ReadFolders();
            if (stamp is null)
            {
                ClearCaches();
            }
            else
            {
                _readStamp = stamp;
                _readFolders = folders;
            }
            return folders;
        }
    }

    /// <summary>
    /// Re-reads the area and refreshes the stage to match it: valid tensors are copied under their
    /// identity names and the JSONL is rewritten when it differs. Returns the merged-catalog rows
    /// and the staged asset per castable ID.
    /// </summary>
    public PhononCustomVoiceStage Refresh(string sourceRevision)
    {
        lock (_gate)
        {
            string? stamp = TryAreaStamp();
            if (stamp is not null
                && _stage is { } cached
                && stamp == _stageStamp
                && string.Equals(sourceRevision, _stageSourceRevision, StringComparison.Ordinal)
                && StageExists(cached))
            {
                return cached;
            }
            List<PhononCustomVoiceFolder> folders = stamp is not null
                && stamp == _readStamp
                && _readFolders is not null
                ? _readFolders
                : ReadFolders();
            var records = new List<VoiceCatalogRecord>(folders.Count);
            var staged = new Dictionary<string, string>(StringComparer.Ordinal);
            var rows = new List<CatalogRow>();
            var emitted = new HashSet<string>(StringComparer.Ordinal);
            bool everyTensorStaged = true;
            foreach (PhononCustomVoiceFolder folder in folders.Where(folder => folder.IsUsable))
            {
                if (StageTensor(folder) is not { } stagedPath)
                {
                    everyTensorStaged = false;
                    records.Add(Record(folder, available: false, sourceRevision));
                }
                else
                {
                    staged[folder.VoiceId!] = stagedPath;
                    rows.Add(Row(folder, stagedPath));
                    records.Add(Record(folder, available: true, sourceRevision));
                }
                emitted.Add(folder.VoiceId!);
            }
            foreach (PhononCustomVoiceFolder folder in folders.Where(folder => !folder.IsUsable))
            {
                // One catalog row per ID. A damaged folder sharing a staged ID adds no row: the
                // usable twin is that reference's row, and the damaged reason stays on the read.
                if (folder.VoiceId is null || (!staged.ContainsKey(folder.VoiceId) && emitted.Add(folder.VoiceId)))
                    records.Add(Record(folder, available: false, sourceRevision));
            }
            bool jsonlWritten = WriteJsonl(rows);
            PhononCustomVoiceStage result = new(_stageRoot, records, staged);
            if (stamp is null)
            {
                ClearCaches();
            }
            else
            {
                _readStamp = stamp;
                _readFolders = folders;
                if (everyTensorStaged && jsonlWritten)
                {
                    _stageStamp = stamp;
                    _stageSourceRevision = sourceRevision;
                    _stage = result;
                }
                else
                {
                    // An incomplete stage is not cached so the next refresh retries the failed copy
                    // or JSONL write instead of keeping the gap until the source files change.
                    ClearStageCache();
                }
            }
            return result;
        }
    }

    private List<PhononCustomVoiceFolder> ReadFolders() => ReadFolders(_areaRoot);

    private void ClearCaches()
    {
        _readStamp = null;
        _readFolders = null;
        ClearStageCache();
    }

    private void ClearStageCache()
    {
        _stageStamp = null;
        _stageSourceRevision = null;
        _stage = null;
    }

    /// <summary>
    /// The folder list and immediate file states that decide whether a cached read or stage still
    /// matches the area. A stat failure returns null so the caller recomputes instead of failing.
    /// </summary>
    private string? TryAreaStamp()
    {
        try
        {
            if (!Directory.Exists(_areaRoot))
                return "";
            string[] folders = Directory.GetDirectories(_areaRoot);
            Array.Sort(folders, StringComparer.Ordinal);
            var stamp = new StringBuilder();
            foreach (string folder in folders)
            {
                stamp.Append(Path.GetFileName(folder)).Append('\n');
                string[] files = Directory.GetFiles(folder);
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string file in files)
                {
                    var info = new FileInfo(file);
                    stamp.Append(Path.GetFileName(file)).Append('|')
                        .Append(info.Length).Append('|')
                        .Append(info.LastWriteTimeUtc.Ticks).Append('\n');
                }
            }
            return stamp.ToString();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool StageExists(PhononCustomVoiceStage stage)
    {
        if (!string.Equals(stage.CatalogDirectory, _stageRoot, StringComparison.Ordinal))
            return false;
        if (!File.Exists(Path.Combine(_stageRoot, "voices.jsonl")))
            return false;
        foreach (string stagedPath in stage.StagedAssets.Values)
        {
            if (!File.Exists(stagedPath))
                return false;
        }
        return true;
    }

    /// <summary>
    /// The static folder-read seam the saved-voice editor shares with this catalog: every immediate
    /// folder with its damage and duplicate marks, no staging and no tensor parsing.
    /// </summary>
    internal static List<PhononCustomVoiceFolder> ReadFolders(string areaRoot)
    {
        string[] folders;
        try
        {
            folders = Directory.Exists(areaRoot) ? Directory.GetDirectories(areaRoot) : [];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        Array.Sort(folders, StringComparer.Ordinal);

        var read = new List<PhononCustomVoiceFolder>(folders.Length);
        foreach (string folder in folders)
            read.Add(InspectFolder(folder, Path.GetFileName(folder)));
        MarkDuplicates(read);
        return read;
    }

    /// <summary>
    /// An internal ID two or more otherwise-complete folders share names no voice, because the ID
    /// is the identity and no folder order picks a winner. Every folder carrying a shared ID gets
    /// the same duplicate problem, so all of them are unavailable until the user removes all but
    /// one; a folder that already failed its own read is not part of the count.
    /// </summary>
    private static void MarkDuplicates(List<PhononCustomVoiceFolder> read)
    {
        Dictionary<string, string[]> shared = read
            .Where(folder => folder.IsUsable && folder.VoiceId is not null)
            .GroupBy(folder => folder.VoiceId!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToDictionary(
                group => group.Key,
                group => group.Select(folder => folder.FolderName).ToArray(),
                StringComparer.Ordinal);
        for (int index = 0; index < read.Count; index++)
        {
            PhononCustomVoiceFolder folder = read[index];
            if (folder.IsUsable && folder.VoiceId is { } id && shared.TryGetValue(id, out string[]? names))
            {
                read[index] = folder with
                {
                    ProblemReason =
                        $"Internal ID '{id}' is duplicated across folders ({string.Join(", ", names)}); "
                        + "remove all but one of them so the ID names a single voice.",
                };
            }
        }
    }

    internal static PhononCustomVoiceFolder InspectFolder(string folder, string name)
    {
        VoicePackageReadResult package;
        try
        {
            package = VoicePackageClips.Read(folder);
        }
        catch (Exception failure) when (failure is ArgumentException)
        {
            return new PhononCustomVoiceFolder(name, null, null, null, $"Package '{name}' is unreadable: {failure.Message}");
        }
        string? tensor = SingleTensor(folder);
        if (tensor is null)
        {
            int tensors = SafeTensorCount(folder);
            return new PhononCustomVoiceFolder(
                name, null, null, package.Metadata,
                $"Package '{name}' expects exactly one .safetensors asset; it has {tensors}.");
        }
        string voiceId = InternalIdOf(Path.GetFileName(tensor));
        if (package.Metadata is null)
        {
            return new PhononCustomVoiceFolder(
                name, voiceId, tensor, null,
                $"Package '{name}' has unusable voice.json: {package.MetadataProblem ?? "the metadata is missing."}");
        }
        if (!string.Equals(package.Metadata.Provider, PhononProvider.ProviderId, StringComparison.Ordinal))
        {
            return new PhononCustomVoiceFolder(
                name, voiceId, tensor, package.Metadata,
                $"Package '{name}' names provider '{package.Metadata.Provider}', which does not match '{PhononProvider.ProviderId}'.");
        }
        return new PhononCustomVoiceFolder(name, voiceId, tensor, package.Metadata, null);
    }

    private static string? SingleTensor(string folder)
    {
        int count = SafeTensorCount(folder);
        return count == 1 ? Directory.GetFiles(folder, "*.safetensors")[0] : null;
    }

    private static int SafeTensorCount(string folder)
    {
        try
        {
            return Directory.GetFiles(folder, "*.safetensors").Length;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>The asset basename without its extension and trailing <c>@epoch</c>.</summary>
    internal static string InternalIdOf(string tensorFileName)
    {
        string id = Path.GetFileNameWithoutExtension(tensorFileName);
        int epoch = id.LastIndexOf('@');
        return epoch > 0 ? id[..epoch] : id;
    }

    /// <summary>
    /// One derived copy per tensor, staged under the identity name ptts resolves from the JSONL.
    /// The copy is rewritten only when the source changed by write time or length, so a refresh
    /// never rewrites a file a running child may be reading.
    /// </summary>
    private string? StageTensor(PhononCustomVoiceFolder folder)
    {
        string destination = Path.Combine(_stageRoot, "voices", folder.VoiceId + ".safetensors");
        string? temp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var source = new FileInfo(folder.AssetPath!);
            var existing = new FileInfo(destination);
            if (!existing.Exists
                || existing.Length != source.Length
                || existing.LastWriteTimeUtc != source.LastWriteTimeUtc)
            {
                temp = AtomicFile.TemporarySibling(destination);
                File.Copy(folder.AssetPath!, temp);
                File.SetLastWriteTimeUtc(temp, source.LastWriteTimeUtc);
                AtomicFile.Replace(temp, destination);
                temp = null;
            }
            return destination;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (temp is not null)
                AtomicFile.DeleteQuietly(temp);
        }
    }

    private bool WriteJsonl(List<CatalogRow> rows)
    {
        string content = string.Join('\n', rows.Select(row => JsonSerializer.Serialize(row))) + "\n";
        string path = Path.Combine(_stageRoot, "voices.jsonl");
        try
        {
            if (File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings() == content.ReplaceLineEndings())
                return true;
            string temp = AtomicFile.TemporarySibling(path);
            File.WriteAllText(temp, content, new System.Text.UTF8Encoding(false));
            AtomicFile.Replace(temp, path);
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // An unwritable stage fails the voices that need it at synthesis time, where the
            // missing staged file names itself; it must not fail the whole catalog read.
            return false;
        }
    }

    private static VoiceCatalogRecord Record(PhononCustomVoiceFolder folder, bool available, string sourceRevision) =>
        new(
            new VoiceReference(PhononProvider.ProviderId, folder.VoiceId ?? folder.FolderName),
            BuiltIn: false,
            DisplayName: folder.Metadata?.Name ?? folder.FolderName,
            Description: !string.IsNullOrWhiteSpace(folder.Metadata?.Note)
                ? folder.Metadata.Note
                : null,
            Gender: folder.Metadata?.Gender ?? VoiceGender.Unknown,
            Accent: folder.Metadata?.Accent ?? VoiceAccent.Unknown,
            sourceRevision,
            Available: available,
            ProblemReason: available ? null : folder.ProblemReason,
            AccentCode: folder.Metadata?.AccentCode);

    /// <summary>
    /// The JSONL row ptts reads, shaped like a built-in catalog row so its loader sees a familiar
    /// record. Language and locale are presentation here: the app pins the language with
    /// <c>--lang</c> and ptts keys a voice by its ID.
    /// </summary>
    private static CatalogRow Row(PhononCustomVoiceFolder folder, string stagedPath) =>
        new(
            Filename: Path.GetFileName(Path.GetDirectoryName(stagedPath)) + "/" + Path.GetFileName(stagedPath),
            Name: folder.Metadata!.Name,
            VoiceId: folder.VoiceId!,
            Language: "en",
            Locale: "en-us",
            Gender: folder.Metadata.Gender switch
            {
                VoiceGender.Male => "male",
                VoiceGender.Female => "female",
                _ => null,
            },
            Description: folder.Metadata.Note);

    private sealed record CatalogRow(
        [property: JsonPropertyName("filename")] string Filename,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("voice_id")] string VoiceId,
        [property: JsonPropertyName("language")] string Language,
        [property: JsonPropertyName("locale")] string Locale,
        [property: JsonPropertyName("gender")] string? Gender,
        [property: JsonPropertyName("description")] string Description);
}
