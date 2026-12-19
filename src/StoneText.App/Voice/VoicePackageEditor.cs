using System.Text;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>One saved voice row for the saved-voice list: provider identity, display metadata, clip
/// counts, and damage text. CatalogVoiceId is the provider's internal voice id (the Phonon tensor
/// basename without <c>.safetensors</c> and <c>@epoch</c>); the folder-name VoiceId stays the list
/// selection key for both providers. AccentCode is the raw two-letter code a Phonon voice carries.</summary>
internal sealed record VoicePackageSummary(
    string VoiceId,
    string FolderPath,
    string DisplayName,
    VoiceGender Gender,
    VoiceAccent Accent,
    string Note,
    int TotalClips,
    int UsableClips,
    string? ProblemReason,
    string Provider,
    string? CatalogVoiceId = null,
    string? AccentCode = null);

internal sealed class VoicePackageClipEdit
{
    internal VoicePackageClipEdit(
        string stem,
        string? wavPath,
        string transcriptPath,
        string transcript,
        double? durationSeconds,
        string? problemReason)
    {
        Stem = stem;
        WavPath = wavPath;
        ExpectedWavPath = wavPath ?? Path.Combine(Path.GetDirectoryName(transcriptPath)!, stem + ".wav");
        TranscriptPath = transcriptPath;
        Transcript = transcript;
        DurationSeconds = durationSeconds;
        ProblemReason = problemReason;
    }

    public string Stem { get; }

    public string? WavPath { get; }

    public string TranscriptPath { get; }

    public string Transcript { get; set; }

    public double? DurationSeconds { get; }

    public string? ProblemReason { get; }

    public bool IsRemoved { get; set; }

    internal string ExpectedWavPath { get; }
}

/// <summary>One staged voice edit: mutable display fields plus ordered clip rows over a load-time baseline.</summary>
internal sealed class VoicePackageEdit
{
    internal VoicePackageEdit(
        string voiceId,
        string folderPath,
        string provider,
        string name,
        VoiceGender gender,
        VoiceAccent accent,
        string note,
        List<VoicePackageClipEdit> clips,
        Dictionary<string, FileState> baseline)
    {
        VoiceId = voiceId;
        FolderPath = folderPath;
        Provider = provider;
        Name = name;
        Gender = gender;
        Accent = accent;
        Note = note;
        Clips = clips;
        Baseline = baseline;
    }

    public string VoiceId { get; }

    public string FolderPath { get; }

    public string Name { get; set; }

    public VoiceGender Gender { get; set; }

    public VoiceAccent Accent { get; set; }

    public string Note { get; set; }

    /// <summary>The raw two-letter accent code a Phonon voice carries (FR); empty clears it. Null for OmniVoice.</summary>
    public string? AccentCode { get; set; }

    /// <summary>The saved golden reference clip filename; null when the package has none or the clip is removed.</summary>
    public string? GoldenClip { get; set; }

    public string? Age { get; set; } = null;

    public IList<VoicePackageClipEdit> Clips { get; }

    internal string Provider { get; }

    internal string? CatalogVoiceId { get; set; }

    internal Dictionary<string, FileState> Baseline { get; }
}

/// <summary>One tracked file state for external-change detection: presence, size, and write time.</summary>
internal sealed record FileState(bool Exists, long Length, long Ticks)
{
    public static FileState Capture(string path)
    {
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            return new FileState(true, info.Length, info.LastWriteTimeUtc.Ticks);
        }

        return new FileState(false, 0, 0);
    }
}

/// <summary>An external change refusal: the folder changed on disk, so the edit needs a reload or an overwrite save.</summary>
internal sealed class VoicePackageConflictException(string message)
    : Exception(message);

/// <summary>Edits saved custom voices in place through the shared folder reader: list, load, stage, save.
/// One editor instance serves one provider area: OmniVoice folders carry clip rows, Phonon folders carry
/// only voice.json and their tensor, which this editor never reads, rewrites, or deletes.</summary>
internal sealed class VoicePackageEditor
{
    private readonly string _areaRoot;
    private readonly string _provider;

    public VoicePackageEditor(string areaRoot, string provider = OmniVoice.OmniVoiceProvider.ProviderId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(areaRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        _areaRoot = Path.GetFullPath(areaRoot);
        _provider = provider;
    }

    public IReadOnlyList<VoicePackageSummary> List()
    {
        if (_provider == Phonon.PhononProvider.ProviderId)
        {
            return Phonon.PhononCustomVoiceCatalog
                .ReadFolders(_areaRoot)
                .Select(folder => new VoicePackageSummary(
                    folder.FolderName,
                    Path.Combine(_areaRoot, folder.FolderName),
                    folder.Metadata?.Name ?? folder.FolderName,
                    folder.Metadata?.Gender ?? VoiceGender.Unknown,
                    folder.Metadata?.Accent ?? VoiceAccent.Unknown,
                    folder.Metadata?.Note ?? "",
                    0,
                    0,
                    folder.ProblemReason,
                    _provider,
                    folder.VoiceId,
                    folder.Metadata?.AccentCode))
                .ToArray();
        }

        if (!Directory.Exists(_areaRoot))
            return [];
        string[] folders;
        try
        {
            folders = Directory.GetDirectories(_areaRoot);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var summaries = new List<VoicePackageSummary>(folders.Length);
        foreach (string folder in folders.OrderBy(value => value, StringComparer.Ordinal))
        {
            string voiceId = Path.GetFileName(folder);
            VoicePackageReadResult package;
            try
            {
                package = VoicePackageClips.Read(folder);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                summaries.Add(new VoicePackageSummary(
                    voiceId, folder, voiceId,
                    VoiceGender.Unknown, VoiceAccent.Unknown, "",
                    0, 0,
                    $"The voice folder could not be read: {failure.Message}",
                    _provider, voiceId));
                continue;
            }

            string damage = string.Join(" ", new[] { package.MetadataProblem }
                .Concat(package.Clips.Select(clip => clip.ProblemReason))
                .Where(reason => !string.IsNullOrWhiteSpace(reason)));
            summaries.Add(new VoicePackageSummary(
                voiceId,
                folder,
                package.Metadata?.Name ?? voiceId,
                package.Metadata?.Gender ?? VoiceGender.Unknown,
                package.Metadata?.Accent ?? VoiceAccent.Unknown,
                package.Metadata?.Note ?? "",
                package.Clips.Count,
                package.Clips.Count(clip => clip.IsUsable),
                damage.Length == 0 ? null : damage,
                _provider,
                voiceId));
        }

        return summaries;
    }

    public VoicePackageEdit Load(string voiceId)
    {
        string folder = FolderFor(voiceId);
        if (!Directory.Exists(folder))
            throw new VoicePackageSaveException(
                $"The voice '{voiceId}' is no longer on disk. Reload the saved-voice list.");
        if (_provider == Phonon.PhononProvider.ProviderId)
            return LoadPhonon(folder);
        return LoadOmniVoice(folder);
    }

    /// <summary>A Phonon load stages only the metadata file: there are no clip rows to track, and the
    /// tensor is never parsed, so its identity comes from the catalog's folder inspection.</summary>
    private static VoicePackageEdit LoadPhonon(string folder)
    {
        string name = Path.GetFileName(folder);
        Phonon.PhononCustomVoiceFolder inspected = Phonon.PhononCustomVoiceCatalog.InspectFolder(folder, name);
        var baseline = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase)
        {
            [MetadataPath(folder)] = FileState.Capture(MetadataPath(folder)),
        };
        return new VoicePackageEdit(
            name,
            folder,
            Phonon.PhononProvider.ProviderId,
            inspected.Metadata?.Name ?? name,
            inspected.Metadata?.Gender ?? VoiceGender.Unknown,
            inspected.Metadata?.Accent ?? VoiceAccent.Unknown,
            inspected.Metadata?.Note ?? "",
            [],
            baseline)
        {
            CatalogVoiceId = inspected.VoiceId,
            AccentCode = inspected.Metadata?.AccentCode,
            Age = inspected.Metadata?.Age,
        };
    }

    private VoicePackageEdit LoadOmniVoice(string folder)
    {
        VoicePackageReadResult package = VoicePackageClips.Read(folder);
        var clips = new List<VoicePackageClipEdit>(package.Clips.Count);
        var baseline = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase)
        {
            [MetadataPath(folder)] = FileState.Capture(MetadataPath(folder)),
        };
        foreach (VoicePackageFolderClip clip in package.Clips)
        {
            string stem = Path.GetFileNameWithoutExtension(clip.WavPath ?? clip.TranscriptPath);
            string transcriptPath = clip.TranscriptPath;
            string wavOrExpected = clip.WavPath ?? Path.Combine(folder, stem + ".wav");
            baseline[wavOrExpected] = FileState.Capture(wavOrExpected);
            baseline[transcriptPath] = FileState.Capture(transcriptPath);
            clips.Add(new VoicePackageClipEdit(
                stem,
                clip.WavPath,
                transcriptPath,
                clip.Transcript ?? "",
                clip.DurationSeconds,
                clip.ProblemReason));
        }

        return new VoicePackageEdit(
            Path.GetFileName(folder),
            folder,
            _provider,
            package.Metadata?.Name ?? Path.GetFileName(folder),
            package.Metadata?.Gender ?? VoiceGender.Unknown,
            package.Metadata?.Accent ?? VoiceAccent.Unknown,
            package.Metadata?.Note ?? "",
            clips,
            baseline)
        {
            CatalogVoiceId = Path.GetFileName(folder),
            AccentCode = package.Metadata?.AccentCode,
            GoldenClip = package.Metadata?.GoldenClip,
            Age = package.Metadata?.Age,
        };
    }

    public VoicePackageSaveResult Save(VoicePackageEdit edit, bool overwriteExternalChanges = false)
    {
        ArgumentNullException.ThrowIfNull(edit);
        string folder = FolderFor(edit.VoiceId);
        if (!string.Equals(Path.GetFullPath(edit.FolderPath), folder, StringComparison.OrdinalIgnoreCase))
            throw new VoicePackageSaveException(
                $"The voice '{edit.VoiceId}' moved since it was loaded. Reload the voice and reapply the edits.");
        if (!Directory.Exists(folder))
            throw new VoicePackageConflictException(
                $"The voice '{edit.VoiceId}' changed on disk and is no longer there. Reload the voice and reapply the edits, or save again with overwrite.");

        Validate(edit);
        if (!overwriteExternalChanges)
            CheckExternalChanges(edit);

        string metadataPath = MetadataPath(folder);
        bool phonon = edit.Provider == Phonon.PhononProvider.ProviderId;
        var metadata = new VoicePackageMetadata(
            2,
            edit.Provider,
            edit.Name,
            edit.Gender,
            edit.Accent,
            edit.Note ?? "",
            phonon ? edit.AccentCode : null,
            phonon ? null : RetainedGoldenClip(edit),
            edit.Age);
        // The folder schema has one codec: the accent is the raw code when set (FR), the enum word
        // otherwise — never the stock conversion shape, which would split the accent in two keys.
        byte[] metadataBytes = VoicePackageMetadataJson.Serialize(metadata);
        if (phonon)
        {
            // A Phonon save is voice.json and nothing else: the tensor is never rewritten or deleted,
            // and there are no clip rows to track.
            try
            {
                WriteIfChanged(edit, metadataPath, metadataBytes);
            }
            catch (VoicePackageSaveException)
            {
                throw;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                throw new VoicePackageSaveException(
                    $"The voice '{edit.VoiceId}' could not be saved: {failure.Message} Retry the save or reload the voice.", failure);
            }

            return new VoicePackageSaveResult(
                folder,
                metadataPath,
                [],
                edit.Provider,
                edit.CatalogVoiceId ?? edit.VoiceId);
        }

        var retained = edit.Clips.Where(clip => !clip.IsRemoved).ToList();
        try
        {
            WriteIfChanged(edit, metadataPath, metadataBytes);
            foreach (VoicePackageClipEdit clip in retained)
                WriteIfChanged(edit, clip.TranscriptPath, Encoding.UTF8.GetBytes(clip.Transcript));
            foreach (VoicePackageClipEdit clip in edit.Clips.Where(clip => clip.IsRemoved))
            {
                DeleteIfPresent(edit, clip.ExpectedWavPath);
                DeleteIfPresent(edit, clip.TranscriptPath);
            }
        }
        catch (VoicePackageSaveException)
        {
            throw;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new VoicePackageSaveException(
                $"The voice '{edit.VoiceId}' could not be saved: {failure.Message} Retry the save or reload the voice.", failure);
        }

        return new VoicePackageSaveResult(
            folder,
            metadataPath,
            retained.Select(clip => clip.WavPath!).ToList(),
            edit.Provider,
            edit.CatalogVoiceId);
    }

    private static string MetadataPath(string folder) => Path.Combine(folder, "voice.json");

    private static string? RetainedGoldenClip(VoicePackageEdit edit)
    {
        if (string.IsNullOrWhiteSpace(edit.GoldenClip))
            return null;
        bool retained = edit.Clips.Any(clip => !clip.IsRemoved
            && string.Equals(
                Path.GetFileName(clip.WavPath ?? clip.ExpectedWavPath),
                edit.GoldenClip,
                StringComparison.OrdinalIgnoreCase));
        return retained ? edit.GoldenClip : null;
    }

    private string FolderFor(string voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId)
            || !string.Equals(Path.GetFileName(voiceId), voiceId, StringComparison.Ordinal)
            || voiceId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || voiceId.Contains(':'))
            throw new VoicePackageSaveException($"The saved voice name is unusable: {voiceId ?? ""}.");
        string folder = Path.GetFullPath(Path.Combine(_areaRoot, voiceId));
        if (!folder.StartsWith(_areaRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new VoicePackageSaveException($"The saved voice name is unusable: {voiceId}.");
        return folder;
    }

    private static void Validate(VoicePackageEdit edit)
    {
        if (string.IsNullOrWhiteSpace(edit.Name))
            throw new VoicePackageSaveException("Name the voice before saving.");
        if (edit.Provider == Phonon.PhononProvider.ProviderId)
        {
            if (edit.AccentCode is { } code
                && (code.Length != 2 || !char.IsAsciiLetterUpper(code[0]) || !char.IsAsciiLetterUpper(code[1])))
                throw new VoicePackageSaveException(
                    "The accent must be two uppercase letters, like FR, or empty for no accent.");
            return;
        }

        List<VoicePackageClipEdit> retained = edit.Clips.Where(clip => !clip.IsRemoved).ToList();
        if (retained.Count == 0)
            throw new VoicePackageSaveException("Keep at least one clip before saving.");
        foreach (VoicePackageClipEdit clip in retained)
        {
            if (clip.WavPath is null || clip.DurationSeconds is not > 0)
                throw new VoicePackageSaveException(
                    $"Remove '{clip.Stem}' before saving: {clip.ProblemReason ?? "its audio cannot be used."}");
            if (string.IsNullOrWhiteSpace(clip.Transcript))
                throw new VoicePackageSaveException(
                    $"Add the missing transcript for '{clip.Stem}' or remove the clip before saving.");
        }
    }

    private static void CheckExternalChanges(VoicePackageEdit edit)
    {
        foreach ((string path, FileState baseline) in edit.Baseline)
        {
            if (!FileState.Capture(path).Equals(baseline))
                throw new VoicePackageConflictException(
                    $"The voice '{edit.VoiceId}' changed on disk ({Path.GetFileName(path)}). Reload the voice and reapply the edits, or save again with overwrite.");
        }
    }

    private static void WriteIfChanged(VoicePackageEdit edit, string path, byte[] desired)
    {
        bool same = false;
        try
        {
            same = File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(desired);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new VoicePackageSaveException(
                $"The voice '{edit.VoiceId}' could not be saved: {failure.Message} Retry the save or reload the voice.", failure);
        }

        if (!same)
            AtomicFile.WriteAllBytesAtomic(path, desired, overwrite: true);
        edit.Baseline[path] = FileState.Capture(path);
    }

    private static void DeleteIfPresent(VoicePackageEdit edit, string? path)
    {
        if (path is null)
            return;
        if (edit.Baseline.TryGetValue(path, out FileState? baseline) && !baseline.Exists && !File.Exists(path) && !Directory.Exists(path))
            return;
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            edit.Baseline[path] = FileState.Capture(path);
            return;
        }

        File.Delete(path);
        edit.Baseline[path] = FileState.Capture(path);
    }
}
