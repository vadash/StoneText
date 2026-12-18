using System.Globalization;
using System.Text;
using Serilog;
using StoneText.App.Audio;
using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>
/// The voice lifecycle: the one place that computes the custom voice area root, merges a drop
/// into the one review source, runs the production transcription and save, and seeds the saved
/// package's configuration note. The Voice screen keeps its bindable state and row commands while
/// the shell keeps its drop gate, pickers, and commands; both delegate the lifecycle steps here.
/// Package folders are read through VoicePackageClips, so a package reads the same in every seam.
/// </summary>
internal sealed class VoiceLifecycle
{
    private static readonly ILogger Log = Serilog.Log.ForContext<VoiceLifecycle>();

    private readonly string _dataRoot;
    private readonly ConfigDocument _document;
    private readonly Action<string> _noteFailure;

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

    /// <summary>The OmniVoice custom voice area the save writes and shares read from disk.</summary>
    public string AreaRoot => AreaRootFor(_dataRoot);

    /// <summary>Computes the OmniVoice custom voice area under one DATA root.</summary>
    public static string AreaRootFor(string dataRoot) =>
        Path.Combine(Path.GetFullPath(dataRoot), "voices", OmniVoice.OmniVoiceProvider.ProviderId);

    /// <summary>The Phonon custom voice area whose folders hold one tensor and voice.json each.</summary>
    public string PhononAreaRoot => PhononAreaRootFor(_dataRoot);

    /// <summary>Computes the Phonon custom voice area under one DATA root.</summary>
    public static string PhononAreaRootFor(string dataRoot) =>
        Path.Combine(Path.GetFullPath(dataRoot), "voices", Phonon.PhononProvider.ProviderId);

    /// <summary>The shared voices folder both provider areas live under; the library's open-folder target.</summary>
    public string VoicesRoot => Path.Combine(Path.GetFullPath(_dataRoot), "voices");


    /// <summary>
    /// The production transcription delegate for one launch, for the Voice screen to transcribe
    /// through: one STT worker run inside its own kill-on-close job under the shared worker
    /// deadlines, reporting its speaker-labeled words. The batch size is the configured
    /// transcription width. Cancellation abandons the run; every failure carries the worker's own
    /// message so the Voice line names the cause.
    /// </summary>
    public static Func<string, CancellationToken, Task<IReadOnlyList<Stt.SttProtocol.SttWord>>> TranscriberFor(
        ViewModels.VoiceSttLaunch? launch, int batchSize = Stt.SttProtocol.DefaultBatchSize) =>
        (path, cancellation) => RunVoiceTranscription(
            launch ?? throw new InvalidOperationException(
                "Voice transcription needs its launch facts from the composition root."),
            path,
            batchSize,
            cancellation);

    /// <summary>
    /// The production merge delegate for one launch, for the Voice screen to turn a drop into the
    /// one merged source the review rows reference. The bundled FFmpeg pair resolves at drop time,
    /// so a missing binary is an in-window line and never a startup failure; the returned pool
    /// owns the temporary merged wav until it is disposed.
    /// </summary>
    public static Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>> PoolFor(
        ViewModels.VoiceSttLaunch? launch) =>
        (paths, cancellation) => Task.Run(
            () =>
            {
                ViewModels.VoiceSttLaunch facts = launch ?? throw new InvalidOperationException(
                    "Voice merging needs its launch facts from the composition root.");
                FfmpegTools tools = FfmpegTools.Resolve(facts.AppRoot);
                return new BundledVoiceSourceMerger(tools).Merge(paths, cancellation);
            },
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

    /// <summary>The saved-voice editor over the OmniVoice custom voice area.</summary>
    public VoicePackageEditor SavedVoiceEditor => new(AreaRoot);

    /// <summary>The saved-voice editor over the Phonon custom voice area: it saves voice.json only.</summary>
    public VoicePackageEditor PhononVoiceEditor => new(PhononAreaRoot, Phonon.PhononProvider.ProviderId);

    /// <summary>Every saved voice of both provider areas, OmniVoice block first, ordinal by folder.</summary>
    public IReadOnlyList<VoicePackageSummary> ListSavedVoices() =>
        [.. SavedVoiceEditor.List(), .. PhononVoiceEditor.List()];

    /// <summary>Loads one saved voice through the editor that owns its provider area.</summary>
    public VoicePackageEdit LoadSavedVoice(string provider, string voiceId) => EditorFor(provider).Load(voiceId);

    /// <summary>
    /// Saves one staged voice edit, then seeds the configuration note from the edited package,
    /// so casting note overlays cannot restore stale text.
    /// </summary>
    public VoicePackageSaveResult SaveVoicePackage(VoicePackageEdit edit, bool overwriteExternalChanges = false)
    {
        VoicePackageSaveResult result = SaveVoicePackageOnly(edit, overwriteExternalChanges);
        SeedSavedVoiceNote(result, edit.Note);
        return result;
    }

    /// <summary>
    /// Writes the package without touching the shared configuration, so a caller can run this
    /// filesystem work off the UI thread and seed the note on the UI thread afterwards.
    /// </summary>
    public VoicePackageSaveResult SaveVoicePackageOnly(VoicePackageEdit edit, bool overwriteExternalChanges = false) =>
        EditorFor(edit.Provider).Save(edit, overwriteExternalChanges);

    private VoicePackageEditor EditorFor(string provider) =>
        provider == Phonon.PhononProvider.ProviderId ? PhononVoiceEditor : SavedVoiceEditor;

    /// Records the packaged note in the configuration under the provider plus internal voice id
    /// (the Phonon tensor-derived id, otherwise the saved package folder), so the picker row the
    /// merged catalog offers shows the note. A cleared note removes it, which matches the picker's
    /// note semantics of showing none.
    /// </summary>
    public void SeedSavedVoiceNote(VoicePackageSaveResult result, string note)
    {
        string slug = Path.GetFileName(result.PackageDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (slug.Length == 0)
            return;
        try
        {
            _document.SetNote(new VoiceReference(result.Provider, result.CatalogVoiceId ?? slug), note);
        }
        catch (BootstrapFailedException failure)
        {
            _noteFailure(failure.Message);
        }
    }

    private static async Task<IReadOnlyList<Stt.SttProtocol.SttWord>> RunVoiceTranscription(
        ViewModels.VoiceSttLaunch launch, string path, int batchSize, CancellationToken cancellation)
    {
        using var job = ProcessControl.JobObject.CreateKillOnClose();
        var client = new Stt.SttWorkerClient(job);
        Log.Debug("Voice transcription started for {File} (batch {Batch}).", path, batchSize);
        string correlationId = Guid.NewGuid().ToString("D");
        var options = new Stt.SttWorkerRunOptions
        {
            PythonExecutable = launch.PythonExecutable,
            WorkerScript = launch.WorkerScript,
            WorkingDirectory = launch.WorkingDirectory,
            RequestLine = Stt.SttProtocol.TranscribeRequest(correlationId, path, batchSize),
            CorrelationId = correlationId,
            HandshakeTimeout = WorkerClient.WorkerClientRun.DefaultHandshakeTimeout,
            TotalTimeout = WorkerClient.WorkerClientRun.DefaultTotalTimeout,
            ExitTimeout = WorkerClient.WorkerClientRun.DefaultExitTimeout,
            CancelGracePeriod = WorkerClient.WorkerClientRun.DefaultCancelGracePeriod,
        };
        Stt.SttWorkerOutcome outcome = await Task.Run(
            () => client.Run(options, cancellation), cancellation).ConfigureAwait(false);
        Log.Debug("Voice worker returned {Words} word(s) for {File}.", outcome.Words.Count, path);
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

/// <summary>
/// One merged voice source: the temporary merged wav the review rows reference and the dropped
/// source paths in drop order. Disposing the pool discards the temporary folder, which is how a
/// new drop replaces the pool and how leaving the Voice screen discards it.
/// </summary>
internal sealed class VoiceSourcePool(string mergedPath, string directory, IReadOnlyList<string> sourcePaths) : IDisposable
{
    private bool _disposed;

    /// <summary>The one merged wav whose timeline every review row references.</summary>
    public string MergedPath { get; } = mergedPath;

    /// <summary>The dropped files in drop order.</summary>
    public IReadOnlyList<string> SourcePaths { get; } = sourcePaths;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The temporary folder is disposable by definition; a handle still open must not
            // turn leaving the screen into a failure line.
        }
    }
}

/// <summary>A merge failure that names the dropped file; the Voice line shows its message.</summary>
internal sealed class VoiceMergeException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Builds the one merged review source from the dropped files: each input is normalized to
/// 24 kHz mono 16-bit PCM, a 300 ms digital-silence wav is generated once when there are two or
/// more inputs, and the concat demuxer joins them in drop order with one silence seam between
/// neighbours and none at either edge. The runner is the production process boundary: production
/// binds the bundled ToolProcess habit and tests bind a recorder.
/// </summary>
internal sealed class BundledVoiceSourceMerger(
    FfmpegTools tools,
    Func<string, IReadOnlyList<string>, string, TimeSpan, CancellationToken, ToolRunResult>? run = null)
{
    /// <summary>The digital-silence seam between dropped files, and the pool's canonical format.</summary>
    public const int SeamMs = 300;
    public const int SampleRateHz = 24_000;

    public static readonly TimeSpan MergeDeadline = TimeSpan.FromMinutes(10);

    private static readonly string SampleRate = SampleRateHz.ToString(CultureInfo.InvariantCulture);
    private static readonly string SeamSeconds = (SeamMs / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
    private static readonly string SilenceSource = $"anullsrc=r={SampleRate}:cl=mono";

    public VoiceSourcePool Merge(IReadOnlyList<string> sources, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
            throw new VoiceMergeException("Drop at least one chapter audio file before reviewing.");
        var files = new List<string>(sources.Count);
        foreach (string source in sources)
        {
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                throw new VoiceMergeException(
                    $"The dropped audio file is missing: {source ?? ""}. Drop it again.");
            files.Add(Path.GetFullPath(source));
        }
        EnsureToolsReadable();

        string folder = Path.Combine(Path.GetTempPath(), "stonetext-voice", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var segments = new List<string>(files.Count);
            for (int index = 0; index < files.Count; index++)
            {
                string name = $"{index:D4}.wav";
                Run(
                    [
                        "-hide_banner", "-nostdin", "-v", "error", "-y",
                        "-i", files[index],
                        "-vn", "-ac", "1", "-ar", SampleRate, "-c:a", "pcm_s16le",
                        name,
                    ],
                    folder,
                    $"The audio file {files[index]} could not be prepared for review",
                    cancellation);
                segments.Add(name);
            }

            string? silence = null;
            if (segments.Count > 1)
            {
                silence = "silence.wav";
                Run(
                    [
                        "-hide_banner", "-nostdin", "-v", "error", "-y",
                        "-f", "lavfi", "-t", SeamSeconds,
                        "-i", SilenceSource,
                        "-ac", "1", "-ar", SampleRate, "-c:a", "pcm_s16le",
                        silence,
                    ],
                    folder,
                    "The 300 ms silence seam could not be prepared",
                    cancellation);
            }

            var list = new StringBuilder("ffconcat version 1.0\n");
            for (int index = 0; index < segments.Count; index++)
            {
                if (index > 0 && silence is not null)
                    list.Append("file '").Append(silence).Append("'\n");
                list.Append("file '").Append(segments[index]).Append("'\n");
            }
            File.WriteAllText(Path.Combine(folder, "concat.txt"), list.ToString(), new UTF8Encoding(false));

            const string mergedName = "merged.wav";
            Run(
                [
                    "-hide_banner", "-nostdin", "-v", "error", "-y",
                    "-f", "concat", "-safe", "0", "-i", "concat.txt",
                    "-c", "copy", mergedName,
                ],
                folder,
                "The dropped files could not be merged for review",
                cancellation);
            string merged = Path.Combine(folder, mergedName);
            if (!File.Exists(merged))
                throw new VoiceMergeException("FFmpeg wrote no merged audio for the dropped files.");
            return new VoiceSourcePool(merged, folder, files);
        }
        catch
        {
            TryDelete(folder);
            throw;
        }
    }

    private void EnsureToolsReadable()
    {
        var missing = new List<string>();
        if (!File.Exists(tools.FfmpegPath))
            missing.Add(tools.FfmpegPath);
        if (!File.Exists(tools.FfprobePath))
            missing.Add(tools.FfprobePath);
        if (missing.Count > 0)
            throw new VoiceMergeException(
                "The bundled FFmpeg tools are missing: " + string.Join(", ", missing)
                + ". Reinstall the application folder with its runtime/ffmpeg pair.");
    }

    private void Run(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        string failureSentence,
        CancellationToken cancellation)
    {
        ToolRunResult result = run is not null
            ? run(tools.FfmpegPath, arguments, workingDirectory, MergeDeadline, cancellation)
            : RunTool(arguments, workingDirectory, cancellation);
        if (result.ExitCode != 0)
            throw new VoiceMergeException(ToolErrorText.Append(failureSentence, result.StandardError));
    }

    private ToolRunResult RunTool(
        IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellation)
    {
        using var process = new ToolProcess();
        return process.Run(tools.FfmpegPath, arguments, workingDirectory, MergeDeadline, cancellation);
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A failed merge already reports its own failure; the leftover temp folder is noise.
        }
    }
}
