using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Serilog;
using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.ProcessControl;

namespace StoneText.App.ViewModels;

/// <summary>
/// The Settings screen: the fifteen tunable config values edited as text, the six audio chain
/// toggles, the automatic CPU budget resolved through the same launch plan the app uses, a
/// processed-audio preview through the injected slice-2 entry, a one-request LLM probe through the
/// injected probe runner, and a commit that writes the validated document through
/// <see cref="ConfigDocument"/>. The view commits on lost focus, on Enter, and at once when the
/// automatic CPU toggle or a chain toggle changes. The store owns every range rule, so a rejected value
/// surfaces the store's own message; this screen only refuses text that is not a whole number and a
/// manual CPU budget above the automatic maximum, which the file itself cannot express.
/// Every refusal keeps the edits and leaves the file untouched. A commit that matches the running
/// document writes nothing and clears the line, so a mere focus change leaves no trace. The screen
/// never claims a live change: a write reports the restart requirement only. A failed write also
/// reaches the window's bottom line through <see cref="FailureRecorded"/>. Import and export work
/// on a picked file: import merges through <see cref="ConfigStore.Import"/>, saves the merged
/// record, and reseeds every field from it so a later commit cannot undo the import.
/// </summary>
internal sealed class SettingsViewModel : INotifyPropertyChanged
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SettingsViewModel>();

    /// <summary>The one success wording: the file is written, the running app still uses the old values.</summary>
    internal const string RestartRequirement = "Saved. Restart StoneText to apply the new values.";

    private readonly ConfigDocument _document;
    private readonly ProcessorTopology _topology;
    private readonly int _automaticThreads;

    private string _edgeSockets;
    private string _cpuThreads;
    private string _phononGpuRequests;
    private string _omniVoiceGpuRequests;
    private string _exportConcurrency;
    private string _llmConcurrency;
    private string _sentenceGapMs;
    private string _paragraphGapMs;
    private string _chapterGapMs;
    private string _roleSwitchGapMs;
    private string _sttBatchSize;
    private string _speakerPauseSplitMs;
    private string _topSpeakers;
    private string _minClipsPerSpeaker;
    private string _maxClipsPerSpeaker;
    private bool _isCpuAuto;
    private bool _equalizerEnabled;
    private bool _deEsserEnabled;
    private bool _compressorEnabled;
    private bool _silenceRemovalEnabled;
    private bool _normalizeEnabled;
    private bool _fadeInEnabled;
    private string _exportContainer = Conversion.OutputPolicy.OpusContainer;
    private readonly IReadOnlyList<string> _exportContainers =
        [Conversion.OutputPolicy.OpusContainer, Conversion.OutputPolicy.M4bContainer];
    private Func<Conversion.OutputPolicy, Func<string, string, string>, Task>? _previewRunner;
    private Func<CancellationToken, Task<string>>? _probeRunner;
    private bool _isProbing;
    private string _statusText = "";
    private string _pronunciationStatusText = "";
    private int _pronunciationEntryCount;
    private Func<string, bool>? _openFolder;

    /// <summary>
    /// <paramref name="document"/> owns the already-loaded record and the writes, and
    /// <paramref name="topology"/> is the startup layout both the app and this screen resolve plans
    /// from. The file is never re-read.
    /// </summary>
    public SettingsViewModel(ConfigDocument document, ProcessorTopology topology)
    {
        _document = document;
        _topology = topology;
        _automaticThreads = PlanThreadsForBudget(ChildLaunchPlan.AutomaticThreadBudget);
        AppConfig config = document.Current;
        _isCpuAuto = config.PhononCpuThreads == ChildLaunchPlan.AutomaticThreadBudget;
        _edgeSockets = Text(config.EdgeConcurrency);
        _cpuThreads = Text(_isCpuAuto ? _automaticThreads : config.PhononCpuThreads);
        _phononGpuRequests = Text(config.PhononGpuRequests);
        _omniVoiceGpuRequests = Text(config.OmniVoiceGpuRequests);
        _exportConcurrency = Text(config.ExportConcurrency);
        _llmConcurrency = Text(config.LlmConcurrency);
        _equalizerEnabled = config.EqualizerEnabled;
        _deEsserEnabled = config.DeEsserEnabled;
        _compressorEnabled = config.CompressorEnabled;
        _silenceRemovalEnabled = config.SilenceRemovalEnabled;
        _normalizeEnabled = config.NormalizeEnabled;
        _fadeInEnabled = config.FadeInEnabled;
        _exportContainer = config.ExportContainer;
        _sentenceGapMs = Text(config.SentenceGapMs);
        _paragraphGapMs = Text(config.ParagraphGapMs);
        _chapterGapMs = Text(config.ChapterGapMs);
        _roleSwitchGapMs = Text(config.RoleSwitchGapMs);
        _sttBatchSize = Text(config.SttBatchSize);
        _speakerPauseSplitMs = Text(config.SpeakerPauseSplitMs);
        _topSpeakers = Text(config.TopSpeakers);
        _minClipsPerSpeaker = Text(config.MinClipsPerSpeaker);
        _maxClipsPerSpeaker = Text(config.MaxClipsPerSpeaker);
        ImportConfigCommand = new RelayCommand(ImportConfig);
        ExportConfigCommand = new RelayCommand(ExportConfig);
        PreviewAudioProcessingCommand = new RelayCommand(
            () => _ = PreviewAudioProcessingAsync(),
            () => _previewRunner is not null);
        TestLlmCommand = new RelayCommand(
            () => _ = TestLlmAsync(),
            () => _probeRunner is not null && !_isProbing);
        ReloadPronunciationCommand = new RelayCommand(() => ReloadPronunciation(publishFailure: true));
        OpenPronunciationFolderCommand = new RelayCommand(
            OpenPronunciationFolder,
            () => _openFolder is not null);
        ReloadPronunciation(publishFailure: false);
    }

    public string EdgeSockets
    {
        get => _edgeSockets;
        set => Set(ref _edgeSockets, value);
    }
    /// <summary>
    /// True while the disk value is automatic; the text then only shows the resolved count. The
    /// toggle commits at once, because it is the one control whose change is already a whole value.
    /// </summary>
    public bool IsCpuAuto
    {
        get => _isCpuAuto;
        set
        {
            if (!Set(ref _isCpuAuto, value))
                return;
            Raise(nameof(IsCpuManual));
            Raise(nameof(CpuPlanThreads));
            Raise(nameof(CpuPlanText));
            Commit();
        }
    }

    public bool IsCpuManual => !_isCpuAuto;

    /// <summary>
    /// The automatic budget the machine resolves to: every sibling of every host core. It is also
    /// the ceiling for a manual budget, so a manual value never plans more threads than automatic.
    /// </summary>
    public int CpuResolvedThreads => _automaticThreads;

    public string CpuThreads
    {
        get => _cpuThreads;
        set
        {
            if (Set(ref _cpuThreads, value))
            {
                Raise(nameof(CpuPlanThreads));
                Raise(nameof(CpuPlanText));
            }
        }
    }

    /// <summary>The threads the plan will actually use: automatic as resolved, manual floored to whole cores.</summary>
    public int CpuPlanThreads => _isCpuAuto
        ? _automaticThreads
        : int.TryParse(_cpuThreads, NumberStyles.Integer, CultureInfo.InvariantCulture, out int threads)
            && threads >= 1
                ? PlanThreadsForBudget(threads)
                : 0;

    /// <summary>The two counts the CPU row shows: what automatic resolves to and what the plan uses.</summary>
    public string CpuPlanText =>
        $"Automatic resolves to {_automaticThreads} threads; the plan uses {CpuPlanThreads} threads.";

    public string PhononGpuRequests
    {
        get => _phononGpuRequests;
        set => Set(ref _phononGpuRequests, value);
    }

    public string OmniVoiceGpuRequests
    {
        get => _omniVoiceGpuRequests;
        set => Set(ref _omniVoiceGpuRequests, value);
    }

    public string ExportConcurrency
    {
        get => _exportConcurrency;
        set => Set(ref _exportConcurrency, value);
    }

    public string LlmConcurrency
    {
        get => _llmConcurrency;
        set => Set(ref _llmConcurrency, value);
    }

    public string SentenceGapMs
    {
        get => _sentenceGapMs;
        set => Set(ref _sentenceGapMs, value);
    }
    public string ParagraphGapMs
    {
        get => _paragraphGapMs;
        set => Set(ref _paragraphGapMs, value);
    }

    public string ChapterGapMs
    {
        get => _chapterGapMs;
        set => Set(ref _chapterGapMs, value);
    }

    public string RoleSwitchGapMs
    {
        get => _roleSwitchGapMs;
        set => Set(ref _roleSwitchGapMs, value);
    }

    public string SttBatchSize
    {
        get => _sttBatchSize;
        set => Set(ref _sttBatchSize, value);
    }

    public string SpeakerPauseSplitMs
    {
        get => _speakerPauseSplitMs;
        set => Set(ref _speakerPauseSplitMs, value);
    }

    public string TopSpeakers
    {
        get => _topSpeakers;
        set => Set(ref _topSpeakers, value);
    }

    public string MinClipsPerSpeaker
    {
        get => _minClipsPerSpeaker;
        set => Set(ref _minClipsPerSpeaker, value);
    }

    public string MaxClipsPerSpeaker
    {
        get => _maxClipsPerSpeaker;
        set => Set(ref _maxClipsPerSpeaker, value);
    }

    /// <summary>Each chain toggle commits at once: a check change is already a whole value.</summary>
    public bool EqualizerEnabled
    {
        get => _equalizerEnabled;
        set
        {
            if (Set(ref _equalizerEnabled, value))
                Commit();
        }
    }

    public bool DeEsserEnabled
    {
        get => _deEsserEnabled;
        set
        {
            if (Set(ref _deEsserEnabled, value))
                Commit();
        }
    }

    public bool CompressorEnabled
    {
        get => _compressorEnabled;
        set
        {
            if (Set(ref _compressorEnabled, value))
                Commit();
        }
    }

    public bool SilenceRemovalEnabled
    {
        get => _silenceRemovalEnabled;
        set
        {
            if (Set(ref _silenceRemovalEnabled, value))
                Commit();
        }
    }

    public bool NormalizeEnabled
    {
        get => _normalizeEnabled;
        set
        {
            if (Set(ref _normalizeEnabled, value))
                Commit();
        }
    }

    public bool FadeInEnabled
    {
        get => _fadeInEnabled;
        set
        {
            if (Set(ref _fadeInEnabled, value))
                Commit();
        }
    }

    /// <summary>The export containers the choice offers, in display order: Ogg Opus parts, then one M4B book.</summary>
    public IReadOnlyList<string> ExportContainers => _exportContainers;

    /// <summary>The chosen export container. A choice change commits at once, because it is already a whole value.</summary>
    public string ExportContainer
    {
        get => _exportContainer;
        set
        {
            if (Set(ref _exportContainer, value))
                Commit();
        }
    }

    /// <summary>The one line: a write's restart requirement, an import or export result, or a refusal.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>The global pronunciation lexicon file for the running DATA root.</summary>
    public string PronunciationPath => PronunciationLexicon.GlobalPath(_document.Current.DataRoot);

    /// <summary>The number of entries the last load read from the global pronunciation lexicon.</summary>
    public int PronunciationEntryCount
    {
        get => _pronunciationEntryCount;
        private set
        {
            if (Set(ref _pronunciationEntryCount, value))
                Raise(nameof(PronunciationEntryCount));
        }
    }

    /// <summary>The last load's entry count or its clear failure message.</summary>
    public string PronunciationStatusText
    {
        get => _pronunciationStatusText;
        private set => Set(ref _pronunciationStatusText, value);
    }

    /// <summary>Opens a folder through the view's shell; null keeps the Open folder button disabled.</summary>
    public Func<string, bool>? OpenFolder
    {
        get => _openFolder;
        set
        {
            _openFolder = value;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Picks the file to import; set by the view and never called by tests directly.</summary>
    public Func<string?>? PickConfigImportPath { get; set; }

    /// <summary>Picks the file to export; set by the view and never called by tests directly.</summary>
    public Func<string?>? PickConfigExportPath { get; set; }

    public ICommand ImportConfigCommand { get; }

    public ICommand ExportConfigCommand { get; }

    /// <summary>Re-reads the global pronunciation lexicon from disk and reports its count or error.</summary>
    public ICommand ReloadPronunciationCommand { get; }

    /// <summary>Opens the DATA root folder that holds the pronunciation lexicon files.</summary>
    public ICommand OpenPronunciationFolderCommand { get; }

    /// <summary>
    /// Runs the fixed preview sentence through the current chain with the gap forced to zero.
    /// The composition root wires the slice-2 processed-preview entry; tests bind a recorder.
    /// Null means no preview voice is available, and the button stays disabled.
    /// </summary>
    public Func<Conversion.OutputPolicy, Func<string, string, string>, Task>? PreviewRunner
    {
        get => _previewRunner;
        set
        {
            _previewRunner = value;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public ICommand PreviewAudioProcessingCommand { get; }

    /// <summary>
    /// Runs the one-request LLM probe. Null means no runner is bound, and the button stays
    /// disabled; a future caller binds a recorder or the online analysis probe here. Tests
    /// bind a recorder.
    /// </summary>
    public Func<CancellationToken, Task<string>>? ProbeRunner
    {
        get => _probeRunner;
        set
        {
            _probeRunner = value;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Runs <see cref="TestLlmAsync"/>; disabled while a probe runs or when no runner is bound.</summary>
    public ICommand TestLlmCommand { get; }

    /// <summary>
    /// Builds the frozen chain policy from the running document: the committed encode and gap
    /// values with the current toggle states, so the preview hears the edits under test.
    /// </summary>
    public Conversion.OutputPolicy ChainPolicyForPreview()
    {
        AppConfig config = _document.Current;
        return Conversion.OutputPolicy.Create(
            config.ExportBitrateBps,
            config.ExportCompressionLevel,
            config.SentenceGapMs,
            config.ParagraphGapMs,
            _equalizerEnabled,
            _deEsserEnabled,
            _compressorEnabled,
            _silenceRemovalEnabled,
            _normalizeEnabled,
            _fadeInEnabled,
            config.ChapterGapMs,
            roleSwitchGapMs: config.RoleSwitchGapMs,
            container: _exportContainer);
    }

    /// <summary>
    /// Runs the preview once through the injected slice-2 entry with the toggle states under
    /// test. The zero-gap filter string belongs to the entry point; this call only passes the
    /// chain delegate through. A failure lands on the Settings line like any other failure.
    /// </summary>
    public async Task PreviewAudioProcessingAsync(CancellationToken cancellation = default)
    {
        if (_previewRunner is null)
            return;
        try
        {
            await _previewRunner(ChainPolicyForPreview(), (source, chain) => source).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            Fail(new Bootstrap.BootstrapFailedException($"Voice preview failed: {failure.Message}"));
        }
    }

    /// <summary>
    /// Runs the probe once through the injected entry and writes its one success line. The command
    /// is disabled for the duration, and a failure lands on the Settings line through the same
    /// failure path a write uses, so the window's failure listener sees it too.
    /// </summary>
    public async Task TestLlmAsync(CancellationToken cancellation = default)
    {
        if (_probeRunner is null)
            return;
        _isProbing = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            StatusText = await _probeRunner(cancellation);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            Fail(new Bootstrap.BootstrapFailedException(failure.Message));
        }
        finally
        {
            _isProbing = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Raised with the same message a failed write puts on the Settings line, so the window's
    /// bottom line names Settings when the user is looking at another screen.
    /// </summary>
    public event Action<string>? FailureRecorded;

    /// <summary>
    /// Raised after a configuration write lands, so the shell can note the restart requirement
    /// as a fact. A refused edit writes nothing and never raises it.
    /// </summary>
    public event Action? ConfigWritten;

    /// <summary>
    /// Writes the edited values as one validated document. The view calls this when a field
    /// loses focus, on Enter, and from the CPU and chain toggles. A draft equal to the running document is not
    /// written and clears the line, so focus movement alone never touches the file. A refusal keeps
    /// every edit and leaves the file at the last value that passed.
    /// </summary>
    public void Commit()
    {
        if (!TryBuildDraft(out AppConfig draft))
            return;
        if (draft == _document.Current)
            return;

        try
        {
            _document.Save(draft);
        }
        catch (BootstrapFailedException failure)
        {
            Fail(failure);
            return;
        }

        StatusText = RestartRequirement;
        ConfigWritten?.Invoke();
    }

    private void ImportConfig()
    {
        string? path = PickConfigImportPath?.Invoke();
        if (path is null)
            return;

        ConfigImport imported;
        try
        {
            imported = ConfigExchange.Import(path, _document.Current);
        }
        catch (BootstrapFailedException failure)
        {
            Log.Error(failure, "Configuration import failed to read {Path}: {Message}", path, failure.Message);
            Fail(failure);
            return;
        }

        try
        {
            _document.Save(imported.Config);
        }
        catch (BootstrapFailedException failure)
        {
            // ConfigDocument.Save already logs the write failure; this line only reports it.
            Fail(failure);
            return;
        }

        Reseed(imported.Config);
        StatusText =
            $"Imported {imported.Applied} values, kept {imported.Kept}, ignored {imported.Ignored}. Saved. Restart StoneText to apply the new values.";
        Log.Information(
            "Configuration imported from {Path}: applied {Applied}, kept {Kept}, ignored {Ignored}.",
            path,
            imported.Applied,
            imported.Kept,
            imported.Ignored);
        ConfigWritten?.Invoke();
    }

    /// <summary>
    /// Re-reads the global pronunciation lexicon. A successful load reports the entry count; a
    /// refusal resets the entry count to zero and puts the clear file or regex error on the
    /// pronunciation line, and the Settings line when <paramref name="publishFailure"/> is true.
    /// </summary>
    public void ReloadPronunciation(bool publishFailure = true)
    {
        try
        {
            PronunciationLexicon lexicon = PronunciationLexicon.Load(_document.Current.DataRoot);
            PronunciationEntryCount = lexicon.Count;
            PronunciationStatusText = lexicon.Count == 0
                ? "No pronunciation entries loaded."
                : $"{lexicon.Count} pronunciation entries loaded.";
        }
        catch (BootstrapFailedException failure)
        {
            PronunciationEntryCount = 0;
            PronunciationStatusText = $"Pronunciation lexicon failed to load: {failure.Message}";
            if (publishFailure)
                Fail(new BootstrapFailedException(PronunciationStatusText));
        }
    }

    private void OpenPronunciationFolder()
    {
        string folder = Path.GetDirectoryName(PronunciationPath) ?? _document.Current.DataRoot;
        try
        {
            Directory.CreateDirectory(folder);
            if (_openFolder is not null && _openFolder(folder))
                return;
        }
        catch (Exception failure)
        {
            Log.Error(failure, "Opening the pronunciation folder failed: {Message}", failure.Message);
            Fail(new BootstrapFailedException($"The pronunciation folder could not be opened: {failure.Message}"));
            return;
        }
        Fail(new BootstrapFailedException("The pronunciation folder could not be opened."));
    }

    private void ExportConfig()
    {
        string? path = PickConfigExportPath?.Invoke();
        if (path is null)
            return;

        try
        {
            ConfigExchange.Export(_document.Current, path);
        }
        catch (BootstrapFailedException failure)
        {
            Fail(failure);
            return;
        }

        StatusText = $"Exported the configuration to {path}.";
    }

    private void Fail(BootstrapFailedException failure)
    {
        StatusText = failure.Message;
        FailureRecorded?.Invoke(failure.Message);
    }

    /// <summary>
    /// Rewrites every field from an imported record without going through the setters: the CPU
    /// toggle's setter commits, and a commit during the reseed would write the stale text back.
    /// </summary>
    private void Reseed(AppConfig config)
    {
        _isCpuAuto = config.PhononCpuThreads == ChildLaunchPlan.AutomaticThreadBudget;
        _edgeSockets = Text(config.EdgeConcurrency);
        _cpuThreads = Text(_isCpuAuto ? _automaticThreads : config.PhononCpuThreads);
        _phononGpuRequests = Text(config.PhononGpuRequests);
        _omniVoiceGpuRequests = Text(config.OmniVoiceGpuRequests);
        _exportConcurrency = Text(config.ExportConcurrency);
        _llmConcurrency = Text(config.LlmConcurrency);
        _sentenceGapMs = Text(config.SentenceGapMs);
        _paragraphGapMs = Text(config.ParagraphGapMs);
        _chapterGapMs = Text(config.ChapterGapMs);
        _roleSwitchGapMs = Text(config.RoleSwitchGapMs);
        _sttBatchSize = Text(config.SttBatchSize);
        _speakerPauseSplitMs = Text(config.SpeakerPauseSplitMs);
        _topSpeakers = Text(config.TopSpeakers);
        _minClipsPerSpeaker = Text(config.MinClipsPerSpeaker);
        _maxClipsPerSpeaker = Text(config.MaxClipsPerSpeaker);
        _equalizerEnabled = config.EqualizerEnabled;
        _deEsserEnabled = config.DeEsserEnabled;
        _compressorEnabled = config.CompressorEnabled;
        _silenceRemovalEnabled = config.SilenceRemovalEnabled;
        _normalizeEnabled = config.NormalizeEnabled;
        _fadeInEnabled = config.FadeInEnabled;
        _exportContainer = config.ExportContainer;

        Raise(nameof(EdgeSockets));
        Raise(nameof(IsCpuAuto));
        Raise(nameof(IsCpuManual));
        Raise(nameof(CpuThreads));
        Raise(nameof(CpuPlanThreads));
        Raise(nameof(CpuPlanText));
        Raise(nameof(PhononGpuRequests));
        Raise(nameof(OmniVoiceGpuRequests));
        Raise(nameof(ExportConcurrency));
        Raise(nameof(LlmConcurrency));
        Raise(nameof(SentenceGapMs));
        Raise(nameof(ParagraphGapMs));
        Raise(nameof(ChapterGapMs));
        Raise(nameof(RoleSwitchGapMs));
        Raise(nameof(SttBatchSize));
        Raise(nameof(SpeakerPauseSplitMs));
        Raise(nameof(TopSpeakers));
        Raise(nameof(MinClipsPerSpeaker));
        Raise(nameof(MaxClipsPerSpeaker));
        Raise(nameof(EqualizerEnabled));
        Raise(nameof(DeEsserEnabled));
        Raise(nameof(CompressorEnabled));
        Raise(nameof(SilenceRemovalEnabled));
        Raise(nameof(NormalizeEnabled));
        Raise(nameof(FadeInEnabled));
        Raise(nameof(ExportContainer));
        Raise(nameof(PronunciationPath));
        ReloadPronunciation(publishFailure: false);
    }

    private bool TryBuildDraft(out AppConfig draft)
    {
        AppConfig current = _document.Current;
        draft = current;
        StatusText = "";
        if (!TryRead(EdgeSockets, "Edge sockets", out int edge))
            return false;
        int cpuThreads;
        if (_isCpuAuto)
        {
            cpuThreads = ChildLaunchPlan.AutomaticThreadBudget;
        }
        else if (!TryRead(CpuThreads, "CPU thread budget", out cpuThreads))
        {
            return false;
        }

        if (!TryRead(PhononGpuRequests, "Phonon GPU requests", out int phononGpu)
            || !TryRead(OmniVoiceGpuRequests, "OmniVoice GPU requests", out int omniVoiceGpu)
            || !TryRead(ExportConcurrency, "Export concurrency", out int export)
            || !TryRead(LlmConcurrency, "LLM concurrency", out int llm)
            || !TryRead(SentenceGapMs, "Sentence gap (ms)", out int sentenceGap)
            || !TryRead(ParagraphGapMs, "Paragraph gap (ms)", out int paragraphGap)
            || !TryRead(ChapterGapMs, "Chapter gap (ms)", out int chapterGap)
            || !TryRead(RoleSwitchGapMs, "Role-switch gap (ms)", out int roleSwitchGap)
            || !TryRead(SttBatchSize, "STT batch size", out int sttBatchSize)
            || !TryRead(SpeakerPauseSplitMs, "Speaker pause split (ms)", out int pauseSplit)
            || !TryRead(TopSpeakers, "Top speakers", out int topSpeakers)
            || !TryRead(MinClipsPerSpeaker, "Minimum clips per speaker", out int minClips)
            || !TryRead(MaxClipsPerSpeaker, "Maximum clips per speaker", out int maxClips))
        {
            return false;
        }

        if (!_isCpuAuto && cpuThreads > _automaticThreads)
        {
            StatusText =
                $"CPU thread budget must not be more than the automatic maximum of {_automaticThreads} threads. Nothing was saved.";
            return false;
        }

        draft = current with
        {
            EdgeConcurrency = edge,
            PhononCpuThreads = cpuThreads,
            PhononGpuRequests = phononGpu,
            OmniVoiceGpuRequests = omniVoiceGpu,
            ExportConcurrency = export,
            LlmConcurrency = llm,
            SentenceGapMs = sentenceGap,
            ParagraphGapMs = paragraphGap,
            ChapterGapMs = chapterGap,
            RoleSwitchGapMs = roleSwitchGap,
            SttBatchSize = sttBatchSize,
            SpeakerPauseSplitMs = pauseSplit,
            TopSpeakers = topSpeakers,
            MinClipsPerSpeaker = minClips,
            MaxClipsPerSpeaker = maxClips,
            EqualizerEnabled = _equalizerEnabled,
            DeEsserEnabled = _deEsserEnabled,
            CompressorEnabled = _compressorEnabled,
            SilenceRemovalEnabled = _silenceRemovalEnabled,
            NormalizeEnabled = _normalizeEnabled,
            FadeInEnabled = _fadeInEnabled,
            ExportContainer = _exportContainer,
        };
        return true;
    }

    private bool TryRead(string text, string label, out int value)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        StatusText = $"{label} must be a whole number. Nothing was saved.";
        return false;
    }

    /// <summary>The sum of the plan's per-child thread counts: what the batch will actually run.</summary>
    private int PlanThreadsForBudget(int cpuThreads) =>
        ChildLaunchPlan.ForSynthesis(_topology, cpuThreads).Slots.Sum(slot => slot.ThreadCount);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Raise(property);
        return true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
