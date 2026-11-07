using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>
/// The voice lifecycle: the one place that computes the custom voice area root, runs the
/// production transcription and save, moves voice files through the exchange, and tracks the
/// most recently saved package with its configuration note seed. The Voice screen keeps its
/// bindable state and row commands while the shell keeps its drop gate, pickers, and commands;
/// both delegate the lifecycle steps here. Clip entries are never parsed here: the exchange and
/// the catalog read them through VoicePackageClips, so a package reads the same in every seam.
/// </summary>
internal sealed class VoiceLifecycle
{
    private readonly string _dataRoot;
    private readonly ConfigDocument _document;
    private readonly Action<string> _noteFailure;
    private string? _lastSavedVoicePackage;

    /// <summary>
    /// Tracks the lifecycle under one DATA root: <paramref name="document"/> receives the note
    /// seed while <paramref name="noteFailure"/> carries a refused seed write, the way the shell
    /// bottom line carries a refused voice write.
    /// </summary>
    public VoiceLifecycle(string dataRoot, ConfigDocument document, Action<string> noteFailure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(noteFailure);
        _dataRoot = dataRoot;
        _document = document;
        _noteFailure = noteFailure;
    }

    /// <summary>The OmniVoice custom voice area the save writes and the import restores under.</summary>
    public string AreaRoot => AreaRootFor(_dataRoot);

    /// <summary>Computes the OmniVoice custom voice area under one DATA root.</summary>
    public static string AreaRootFor(string dataRoot) =>
        Path.Combine(Path.GetFullPath(dataRoot), "voices", OmniVoice.OmniVoiceProvider.ProviderId);

    /// <summary>
    /// The most recently saved voice package folder in this session, or null before the first
    /// save lands. Export moves this package rather than the name box slug, so the file always
    /// matches a package the save wrote.
    /// </summary>
    public string? LastSavedVoicePackage => _lastSavedVoicePackage;

    /// <summary>
    /// The production transcription delegate for one launch, for the Voice screen to transcribe
    /// through: one STT worker run inside its own kill-on-close job under the shared worker
    /// deadlines, reporting its words. Cancellation abandons the run; every failure carries the
    /// worker's own message so the Voice line names the cause.
    /// </summary>
    public static Func<string, CancellationToken, Task<IReadOnlyList<Stt.SttProtocol.SttWord>>> TranscriberFor(
        ViewModels.VoiceSttLaunch? launch) =>
        (path, cancellation) => RunVoiceTranscription(
            launch ?? throw new InvalidOperationException(
                "Voice transcription needs its launch facts from the composition root."),
            path,
            cancellation);

    /// <summary>
    /// The production save delegate for one launch and DATA root, for the Voice screen to save
    /// through: one voice package under the OmniVoice provider's custom voice area, through the
    /// bundled FFmpeg pair resolved at save time, so a missing binary is a save-time in-window
    /// line and never a startup failure.
    /// </summary>
    public static Func<ViewModels.VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>> SaverFor(
        ViewModels.VoiceSttLaunch? launch, string dataRoot) =>
        (arguments, cancellation) => RunVoiceSave(
            launch ?? throw new InvalidOperationException(
                "Voice save needs its launch facts from the composition root."),
            dataRoot,
            arguments,
            cancellation);

    /// <summary>
    /// Builds the one voice package request the save writes: the held chapter source, the kept
    /// rows, the voice identity fields, and the OmniVoice provider with its custom voice area.
    /// </summary>
    public static VoicePackageRequest BuildSaveRequest(string dataRoot, ViewModels.VoiceSaveArguments arguments)
    {
        string areaRoot = AreaRootFor(dataRoot);
        return new VoicePackageRequest(
            arguments.SourcePath,
            arguments.KeptClips,
            arguments.Name,
            arguments.Gender,
            arguments.Accent,
            arguments.Note,
            OmniVoice.OmniVoiceProvider.ProviderId,
            areaRoot);
    }

    /// <summary>
    /// Exports one saved package as one .stonevoice file. Every failure names the picked path
    /// first, so the Voice line shows it.
    /// </summary>
    public static void ExportPackage(string packageDirectory, string exportPath) =>
        VoiceFileExchange.Export(packageDirectory, exportPath);

    /// <summary>
    /// Restores one voice file under the area root by its metadata id; the returned path is the
    /// restored package folder. A malformed file restores nothing.
    /// </summary>
    public string ImportPackage(string importPath) =>
        VoiceFileExchange.Import(importPath, AreaRoot);

    /// <summary>
    /// Reads the restored package's catalog record for its stage line and note seed, or null
    /// when the area holds no package under that id.
    /// </summary>
    public VoiceCatalogRecord? FindImportedRecord(string voiceId) =>
        CustomVoiceCatalog.Read(AreaRoot, OmniVoice.OmniVoiceProvider.ProviderId).Records.FirstOrDefault(
            candidate => candidate.Reference.VoiceId == voiceId);

    /// <summary>
    /// Records the packaged note in the configuration under the saved package slug, so the
    /// picker row the merged catalog offers shows the note. A cleared note removes it, which
    /// matches the picker's note semantics of showing none.
    /// </summary>
    public void SeedSavedVoiceNote(VoicePackageSaveResult result, string note)
    {
        string slug = Path.GetFileName(result.PackageDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (slug.Length == 0)
            return;
        // Export moves the most recent package, so every save refreshes it here on the
        // composition-root context, the same place the note seed runs.
        _lastSavedVoicePackage = result.PackageDirectory;
        try
        {
            _document.SetNote(new VoiceReference(OmniVoice.OmniVoiceProvider.ProviderId, slug), note);
        }
        catch (BootstrapFailedException failure)
        {
            _noteFailure(failure.Message);
        }
    }

    private static async Task<IReadOnlyList<Stt.SttProtocol.SttWord>> RunVoiceTranscription(
        ViewModels.VoiceSttLaunch launch, string path, CancellationToken cancellation)
    {
        using var job = ProcessControl.JobObject.CreateKillOnClose();
        var client = new Stt.SttWorkerClient(job);
        string correlationId = Guid.NewGuid().ToString("D");
        var options = new Stt.SttWorkerRunOptions
        {
            PythonExecutable = launch.PythonExecutable,
            WorkerScript = launch.WorkerScript,
            WorkingDirectory = launch.WorkingDirectory,
            RequestLine = Stt.SttProtocol.TranscribeRequest(correlationId, path),
            CorrelationId = correlationId,
            HandshakeTimeout = WorkerClient.WorkerClientRun.DefaultHandshakeTimeout,
            TotalTimeout = WorkerClient.WorkerClientRun.DefaultTotalTimeout,
            ExitTimeout = WorkerClient.WorkerClientRun.DefaultExitTimeout,
            CancelGracePeriod = WorkerClient.WorkerClientRun.DefaultCancelGracePeriod,
        };
        Stt.SttWorkerOutcome outcome = await Task.Run(
            () => client.Run(options, cancellation), cancellation).ConfigureAwait(false);
        return outcome.Words;
    }

    private static Task<VoicePackageSaveResult> RunVoiceSave(
        ViewModels.VoiceSttLaunch launch, string dataRoot, ViewModels.VoiceSaveArguments arguments, CancellationToken cancellation)
    {
        Audio.FfmpegTools tools = Audio.FfmpegTools.Resolve(launch.AppRoot);
        VoicePackageRequest request = BuildSaveRequest(dataRoot, arguments);
        return Task.Run(
            () => new BundledVoicePackageWriter(tools).Save(request, cancellation), cancellation);
    }
}
