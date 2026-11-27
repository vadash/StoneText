using System.Text;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>One saved voice row for the saved-voice list: identity, display metadata, clip counts, and damage text.</summary>
internal sealed record VoicePackageSummary(
    string VoiceId,
    string FolderPath,
    string DisplayName,
    VoiceGender Gender,
    VoiceAccent Accent,
    string Note,
    int TotalClips,
    int UsableClips,
    string? ProblemReason);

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

    public IList<VoicePackageClipEdit> Clips { get; }

    internal string Provider { get; }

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

/// <summary>Edits saved custom voices in place through the shared folder reader: list, load, stage, save.</summary>
internal sealed class VoicePackageEditor
{
    private readonly string _areaRoot;

    public VoicePackageEditor(string areaRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(areaRoot);
        _areaRoot = Path.GetFullPath(areaRoot);
    }

    public IReadOnlyList<VoicePackageSummary> List()
    {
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
                    $"The voice folder could not be read: {failure.Message}"));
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
                damage.Length == 0 ? null : damage));
        }

        return summaries;
    }

    public VoicePackageEdit Load(string voiceId)
    {
        string folder = FolderFor(voiceId);
        if (!Directory.Exists(folder))
            throw new VoicePackageSaveException(
                $"The voice '{voiceId}' is no longer on disk. Reload the saved-voice list.");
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
            package.Metadata?.Provider ?? OmniVoice.OmniVoiceProvider.ProviderId,
            package.Metadata?.Name ?? Path.GetFileName(folder),
            package.Metadata?.Gender ?? VoiceGender.Unknown,
            package.Metadata?.Accent ?? VoiceAccent.Unknown,
            package.Metadata?.Note ?? "",
            clips,
            baseline);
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
        var metadata = new VoicePackageMetadata(
            2,
            edit.Provider,
            edit.Name,
            edit.Gender,
            edit.Accent,
            edit.Note ?? "");
        byte[] metadataBytes = ConversionJson.SerializeToUtf8(metadata);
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
            retained.Select(clip => clip.WavPath!).ToList());
    }

    private static string MetadataPath(string folder) => Path.Combine(folder, "voice.json");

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
