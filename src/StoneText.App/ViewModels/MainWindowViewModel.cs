using System.Collections.ObjectModel;
using System.Windows.Input;
using Serilog;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// UI view model for the import control with its chapter list and bulk inclusion, the analysis
/// review with its explicit rename/merge commands over selected rows, the casting screen, and the
/// conversion start/cancel with its stage, progress, failure, and unfinished-conversion lock.
/// Import, analysis, and conversion work runs off the dispatcher; rows and failure messages are
/// marshalled back to the caller's context.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MainWindowViewModel>();

    private readonly BookWorkflow _workflow;
    private readonly Action<Action> _marshal;
    private readonly Action<bool>? _applyTheme;
    private readonly Func<OnlineAnalysisRunner>? _createOnlineRunner;
    private readonly Func<int, WorkerLoadSample?>? _workerLoadProbe;
    private readonly Func<string, bool>? _confirmDiscard;
    private readonly Func<DateTimeOffset> _clock;
    private bool _importing;
    private BookState.RunScope? _analysisRun;

    /// <summary>
    /// Set while a bulk inclusion write drives its own rows, so the per-row hook publishes nothing
    /// and the action reports once when it finishes.
    /// </summary>
    private bool _bulkInclusionWrite;

    /// <summary>
    /// <paramref name="isDarkTheme"/> seeds the rail toggle and <paramref name="applyTheme"/>
    /// receives each new value; the view owns the palette, so this type never names it.
    /// <paramref name="settings"/> is built from the config record already loaded at startup, so
    /// this type never reads the config file. <paramref name="document"/> is the same live record,
    /// passed to the casting screen so a ban or note is written as the user makes it.
    /// <paramref name="sttLaunch"/> carries the STT worker launch facts from the composition root.
    /// <paramref name="transcribe"/>, <paramref name="save"/>, <paramref name="merge"/>, and
    /// <paramref name="packing"/> override the Voice transcription, one-speaker package save,
    /// drop merger, and packing tunables; all default to the production runs, so tests script
    /// words through the same constructor the app uses.
    /// <paramref name="llmEntryCount"/> counts the LLM entries beside the executable; a null or
    /// missing count reads as zero so the online source stays unavailable. Tests script a
    /// count to avoid real-file reads in unit tests.
    /// <paramref name="createOnlineRunner"/> builds the online pipeline over the live entries;
    /// null disables online analysis, so BookNLP tests never construct the wire.
    /// <paramref name="workerLoadProbe"/> samples one worker process for the analysis header
    /// gauge; null hides the gauge, and the window passes the production private-memory probe.
    /// <paramref name="semanticMatcher"/> optionally checks safe Uncertain aliases over the
    /// shared online transport; null leaves only local matching available.
    /// <paramref name="clock"/> reads the wall clock for the elapsed segment; tests script it,
    /// the app reads the local clock, and the dock shares the same reading.
    /// <paramref name="confirmDiscard"/> asks the user to confirm deleting an unfinished
    /// conversion's working data; null skips the prompt, so tests and non-UI hosts never open one.
    /// <paramref name="post"/> queues a UI update without waiting for the UI thread; null falls
    /// back to <paramref name="marshal"/>, so tests and non-UI hosts stay inline.
    public MainWindowViewModel(
        BookWorkflow workflow,
        TtsProviderRegistry providers,
        Action<Action> marshal,
        SettingsViewModel settings,
        IPreviewPlayer player,
        ConfigDocument document,
        bool isDarkTheme = true,
        Action<bool>? applyTheme = null,
        VoiceSttLaunch? sttLaunch = null,
        Func<string, CancellationToken, Task<IReadOnlyList<Stt.SttProtocol.SttWord>>>? transcribe = null,
        Func<VoiceSaveArguments, CancellationToken, Task<Voice.VoicePackageSaveResult>>? save = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<Voice.VoiceSourcePool>>? merge = null,
        Voice.VoicePackingSettings? packing = null,
        Func<int?>? llmEntryCount = null,
        Func<OnlineAnalysisRunner>? createOnlineRunner = null,
        Func<int, WorkerLoadSample?>? workerLoadProbe = null,
        Func<DateTimeOffset>? clock = null,
        Func<string, bool>? voiceOpenFolder = null,
        Action<string>? voiceCopyPath = null,
        Func<CarryOverReview, CancellationToken, Task<IReadOnlyList<CarryOverSemanticMatch>>>? semanticMatcher = null,
        Func<string, bool>? confirmDiscard = null,
        Action<Action>? post = null)
    {
        _workflow = workflow;
        _marshal = marshal;
        _applyTheme = applyTheme;
        _createOnlineRunner = createOnlineRunner;
        _workerLoadProbe = workerLoadProbe;
        _semanticMatcher = semanticMatcher;
        _confirmDiscard = confirmDiscard;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _document = document;
        _llmEntryCount = Math.Max(0, llmEntryCount?.Invoke() ?? 0);
        _onlineStreamingEnabled = document.Current.OnlineStreamingEnabled;
        SelectBookNlpCommand = new RelayCommand(() => SelectedAttributionSource = AttributionSource.BookNlp);
        SelectOnlineCommand = new RelayCommand(
            () => SelectedAttributionSource = AttributionSource.Online,
            () => CanSelectOnline);
        Settings = settings;
        IsDarkTheme = isDarkTheme;
        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        Activity = new ActivityDockViewModel(marshal, workflow.DataRoot, _clock);
        Casting = new CastingViewModel(workflow, providers, marshal, player, document, Activity, post);
        var voiceLifecycle = new StoneText.App.Voice.VoiceLifecycle(
            workflow.DataRoot,
            document,
            message => NoteFailure(AppScreen.Voice, message));
        Voice = new VoiceViewModel(
            transcribe ?? StoneText.App.Voice.VoiceLifecycle.TranscriberFor(
                sttLaunch, document.Current.SttBatchSize),
            player,
            save ?? StoneText.App.Voice.VoiceLifecycle.SaverFor(sttLaunch, workflow.DataRoot),
            merge ?? (sttLaunch is null ? null : StoneText.App.Voice.VoiceLifecycle.PoolFor(sttLaunch)),
            packing ?? StoneText.App.Voice.VoicePackingSettings.FromConfig(document.Current));
        VoiceLibrary = new VoiceLibraryViewModel(
            voiceLifecycle,
            player,
            audition: Casting.Audition,
            refreshCatalogAsync: () => Casting.StartupRefreshAsync(),
            openFolder: voiceOpenFolder,
            copyPath: voiceCopyPath);
        Voice.StopSavedPreview = VoiceLibrary.ClearPlayingHighlight;
        Voice.CreationPreviewStarted += VoiceLibrary.ClearPlayingHighlight;
        VoiceLibrary.StopCreationPreview = Voice.ClearPlayingHighlight;
        VoiceLibrary.SavedPreviewStarted += Voice.ClearPlayingHighlight;
        Voice.SaveCompleted += voiceLifecycle.SeedSavedVoiceNote;
        Voice.SaveCompleted += (result, _) => Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.Voice,
            $"Voice package saved: {result.ClipFiles.Count} clips.");
        Voice.SaveCompleted += (_, _) =>
        {
            VoiceLibrary.RefreshList();
            _ = Casting.StartupRefreshAsync();
        };
        Voice.FailureRecorded += message => NoteFailure(AppScreen.Voice, message);
        Casting.FailureRecorded += message => NoteFailure(AppScreen.Casting, message);
        Casting.WarningRecorded += message => NoteWarning(AppScreen.Casting, message);
        Settings.FailureRecorded += message => NoteFailure(AppScreen.Settings, message);
        Settings.ConfigWritten += () => Activity.Note(
            StoneText.App.Activity.ActivityKind.Note,
            StoneText.App.Activity.ActivityScope.App,
            "Settings saved. Restart StoneText to apply the new values.");
        foreach (TtsProviderDescription description in providers.Descriptions.Where(description => !description.Available))
            Activity.Note(
                StoneText.App.Activity.ActivityKind.Error,
                StoneText.App.Activity.ActivityScope.Casting,
                $"{VoiceDisplay.ProviderLabel(description.ProviderId)} is unavailable: {description.AvailabilityReason ?? "no reason given"}");
        Casting.PropertyChanged += OnCastingPropertyChanged;
        VoiceAudioCommand = new RelayCommand(() => RequestVoiceAudio(), () => PickVoiceAudioPath is not null);
        ShowBookCommand = new RelayCommand(() => ShowScreen(AppScreen.Book));
        ShowReviewCommand = new RelayCommand(() => ShowScreen(AppScreen.Review));
        _activityPhase = _workflow.ReadSnapshot().Conversion.Phase;
        ShowCarryOverCommand = new RelayCommand(
            () => ShowScreen(AppScreen.CarryOver),
            () => _workflow.ReadSnapshot().CarryOver is not null);
        SelectCertainCarryOverCommand = new RelayCommand(
            () => SelectCertainCarryOver(),
            () => CanEditCarryOver(_workflow.ReadSnapshot())
                && _workflow.ReadSnapshot().CarryOverReview!.Candidates.Any(candidate => candidate.IsCertain && candidate.CanSelect));
        ApplySelectedCarryOverCommand = new RelayCommand(
            () => ApplySelectedCarryOver(),
            () => CanEditCarryOver(_workflow.ReadSnapshot())
                && _workflow.ReadSnapshot().CarryOverReview!.HasSelectedPending);
        RefreshCarryOverMatchesCommand = new RelayCommand(
            () => RefreshCarryOverMatches(),
            () => CanRefreshCarryOver(_workflow.ReadSnapshot()));
        ToggleCarryOverCandidateCommand = new RelayCommand(
            parameter => ToggleCarryOverCandidate(parameter as string),
            parameter => parameter is string && CanEditCarryOver(_workflow.ReadSnapshot()));
        DropCarriedVoiceCommand = new RelayCommand(
            parameter => DropCarriedVoice(parameter as string),
            parameter => parameter is string && CanEditCarryOver(_workflow.ReadSnapshot()));
        ReconfirmCarriedVoiceCommand = new RelayCommand(
            parameter => ReconfirmCarriedVoice(parameter as string),
            parameter => parameter is string && CanEditCarryOver(_workflow.ReadSnapshot()));
        CheckUncertainCarryOverCommand = new RelayCommand(
            () => _ = CheckUncertainCarryOverAsync(),
            () => CanCheckCarryOverSemantic());
        ShowCastingCommand = new RelayCommand(() => ShowScreen(AppScreen.Casting));
        ShowConversionCommand = new RelayCommand(() => ShowScreen(AppScreen.Conversion));
        ShowSettingsCommand = new RelayCommand(() => ShowScreen(AppScreen.Settings));
        ShowHelpCommand = new RelayCommand(() => ShowScreen(AppScreen.Help));
        ShowVoiceCommand = new RelayCommand(() => ShowScreen(AppScreen.Voice));
        RailEntries =
        [
            new RailEntryViewModel(AppScreen.Book, "Book", MarkerFor(AppScreen.Book), "RailBook", ShowBookCommand),
            new RailEntryViewModel(AppScreen.Review, "Review", MarkerFor(AppScreen.Review), "RailReview", ShowReviewCommand),
            new RailEntryViewModel(AppScreen.CarryOver, "Carry-over", MarkerFor(AppScreen.CarryOver), "RailCarryOver", ShowCarryOverCommand),
            new RailEntryViewModel(AppScreen.Casting, "Casting", MarkerFor(AppScreen.Casting), "RailCasting", ShowCastingCommand),
            new RailEntryViewModel(AppScreen.Conversion, "Conversion", MarkerFor(AppScreen.Conversion), "RailConversion", ShowConversionCommand),
        ];
        ImportCommand = new RelayCommand(
            () => _ = ImportAsync(), () => !_importing && CanImport);
        CarryOverCommand = new RelayCommand(
            () => _ = CarryOverAsync(), () => CanCarryOver(_workflow.ReadSnapshot(), _readingCarryOver));
        ReplaceCommand = new RelayCommand(() => _ = ReplaceAsync(), () => IsReplaceStaged && CanImport);
        DismissReplaceCommand = new RelayCommand(DismissReplace, () => IsReplaceStaged);
        IncludeAllCommand = new RelayCommand(() => SetEveryChapterIncluded(true), () => CanSetEveryChapter);
        IncludeNoneCommand = new RelayCommand(() => SetEveryChapterIncluded(false), () => CanSetEveryChapter);
        AnalyzeCommand = new RelayCommand(() => _ = AnalyzeAsync(), () => CanAnalyze);
        CancelAnalysisCommand = new RelayCommand(() => _workflow.CancelAnalysis(), () => IsAnalyzing);
        RenameCommand = new RelayCommand(RenameSelected, parameter => CanEditReview && SelectedRows(parameter).Count() == 1);
        MergeCommand = new RelayCommand(MergeSelected, parameter => CanEditReview && SelectedRows(parameter).Count() >= 2);
        StageMergeCommand = new RelayCommand(StageMerge, parameter => CanEditReview && SelectedRows(parameter).Count() >= 2);
        ConfirmMergeCommand = new RelayCommand(ConfirmMerge, () => IsMergeStaged && CanEditReview);
        DismissMergeCommand = new RelayCommand(DismissMerge, () => IsMergeStaged);
        StartConversionCommand = new RelayCommand(
            () =>
            {
                ShowScreen(AppScreen.Conversion);
                _ = StartConversionAsync();
            },
            () => CanStartConversion);
        CancelConversionCommand = new RelayCommand(() => _workflow.CancelConversion(), () => IsConverting);
        ResumeConversionCommand = new RelayCommand(() => _ = ResumeConversionAsync(), () => CanSettleRecovery);
        DiscardConversionCommand = new RelayCommand(() => _ = DiscardConversionAsync(), () => CanSettleRecovery);
        PrimaryActionCommand = new RelayCommand(RunPrimaryAction, CanRunPrimaryAction);
        DismissStagedBarCommand = new RelayCommand(DismissStagedBar, CanDismissStagedBar);
        ToggleChapterInclusionCommand = new RelayCommand(ToggleChapterInclusion, CanToggleChapterInclusion);
        SyncRecoveryOffer();
        ActiveScreen = IsRecoveryOffered ? AppScreen.Conversion : AppScreen.Book;
        RaiseActiveScreen();
        SyncShellStatus();
    }

    /// <summary>Continues the offered unfinished conversion; enabled outside a run.</summary>
    public ICommand ResumeConversionCommand { get; }

    /// <summary>Deletes the offered unfinished conversion's work tree; enabled outside a run.</summary>
    public ICommand DiscardConversionCommand { get; }

    /// <summary>True while a valid unfinished conversion is offered on launch.</summary>
    public bool IsRecoveryOffered => _workflow.ReadSnapshot().Unfinished is not null;

    private string _recoveryNoticeText = "";

    /// <summary>
    /// The offer line: the frozen book name and the committed and total chunk counts, plus what
    /// Resume and Discard each do. Empty when nothing is offered.
    /// </summary>
    public string RecoveryNoticeText
    {
        get => _recoveryNoticeText;
        private set
        {
            if (_recoveryNoticeText == value) return;
            _recoveryNoticeText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(RecoveryNoticeText)));
        }
    }

    /// <summary>The casting screen; it works on the live import because previews go to its preview area.</summary>
    public CastingViewModel Casting { get; }

    /// <summary>
    /// The Activity dock the view binds: the session's fact stream the shell composes from imports,
    /// analyses, review edits, catalog reads, previews, conversions, voice saves, and failures.
    /// Slice 3 binds it; this type only composes its facts.
    /// </summary>
    public ActivityDockViewModel Activity { get; }

    /// <summary>The settings screen; it saves through the store and never re-reads the file.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>
    /// The frozen-book line, empty exactly while the snapshot is unlocked, naming which fact
    /// holds the lock: a run in flight, an unfinished conversion offered, or a written checkpoint.
    /// </summary>
    public string ConversionLockedText => LockNoticeFor(_workflow.ReadSnapshot().Lock);

    /// <summary>Resume and discard share one gate: something is offered and no run owns it.</summary>
    private bool CanSettleRecovery => _workflow.ReadSnapshot() is { Unfinished: not null, ConversionInFlight: false };

    /// <summary>The Voice screen; this slice owns only its empty state, never the live book.</summary>
    public VoiceViewModel Voice { get; }

    /// <summary>The saved-voice list/detail over the custom voice area; entry refreshes it.</summary>
    public VoiceLibraryViewModel VoiceLibrary { get; }

    /// <summary>
    /// The window has loaded: run the one automatic catalog read, after the provider availability
    /// check, and then run the Casting screen's open trigger, so the background warm-up fills the
    /// preview cache while the user works. The read's own failures are reported by the screen and
    /// never stop the window from opening or the open trigger from running.
    /// </summary>
    public void Start() => _ = StartAsync();

    private async Task StartAsync()
    {
        await Casting.StartupRefreshAsync().ConfigureAwait(true);
        Casting.NotifyCastingOpened();
    }

    private bool CanImport => ImportRefusalFor(_workflow.ReadSnapshot(), _importing) is null;
    /// <summary>
    /// The one import gate and its refusal wording, in gate order: a Book lock first, then a
    /// running analysis, then this view's own import. One function keeps the button's enablement
    /// and the refusal line from disagreeing about which fact refuses a request, since a refusal
    /// must name the actual gate that held.
    /// </summary>
    internal static string? ImportRefusalFor(BookSnapshot book, bool importing)
    {
        if (book.IsBookLocked)
            return "Import refused: " + BookSnapshot.LockNoticeFor(book.Lock);
        if (book.AnalysisInFlight)
            return "Import refused: an analysis is running; wait for it to finish or cancel it.";
        if (importing)
            return "Import refused: an import is already running.";
        return null;
    }

    /// <summary>Whether any cast role holds a voice, which is what a replacement clears.</summary>
    internal static bool HasCast(BookSnapshot book) =>
        book.Cast.RoleStates.Any(state => state.Assignment is not null);

    /// <summary>
    /// The bulk pair's one gate: the same freeze the chapter checkbox obeys, and a live import
    /// whose chapters the write can move.
    /// </summary>
    private bool CanSetEveryChapter => CanEditInclusion && _workflow.ReadSnapshot().HasImport;

    /// <summary>
    /// Moves every chapter of the live import through one gated write, then republishes each row
    /// and the count once. The per-row hook is muted for the whole action, so a five-hundred
    /// chapter book publishes one status line instead of five hundred.
    /// </summary>
    private void SetEveryChapterIncluded(bool included)
    {
        _bulkInclusionWrite = true;
        try
        {
            _workflow.SetChaptersIncluded(included);
            foreach (ChapterRowViewModel row in Rows)
                row.RepublishIncluded();
        }
        finally
        {
            _bulkInclusionWrite = false;
        }
        SyncShellStatus();
    }

    /// <summary>
    /// Whether an import request must stage the Replace bar instead of importing now: the live
    /// book already carries analysis or a cast, which a fresh import would clear.
    /// </summary>
    internal static bool ImportStagesReplace(BookSnapshot book) =>
        book.HasImport && (book.Analysis is not null || HasCast(book));

    private bool CanAnalyze
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return !_importing && !book.AnalysisInFlight && !book.IsBookLocked
                && book.HasImport
                && !book.AnalysisAttempted;
        }
    }

    /// <summary>
    /// Review edits operate on the live analysis: they gate during import and analysis work,
    /// whenever no successful result is committed (unanalysed, cancelled, failed, or after a
    /// fresh import cleared the review) and once a conversion holds the book. The review rows bind
    /// it, so the rename boxes read only exactly while the commands refuse.
    /// </summary>
    public bool CanEditReview
    {
        get
        {
            BookSnapshot book = _workflow.ReadSnapshot();
            return !_importing && !book.AnalysisInFlight && !book.IsBookLocked
                && book.Analysis is not null;
        }
    }

    public ObservableCollection<ChapterRowViewModel> Rows { get; } = [];

    /// <summary>Marks every chapter of the live import included in one write.</summary>
    public ICommand IncludeAllCommand { get; }

    /// <summary>Marks every chapter of the live import excluded in one write.</summary>
    public ICommand IncludeNoneCommand { get; }

    public ObservableCollection<CharacterReviewRowViewModel> ReviewRows { get; } = [];

    public ICommand ImportCommand { get; }

    /// <summary>Runs the staged import; enabled only while the Replace bar stands and the gate is open.</summary>
    public ICommand ReplaceCommand { get; }

    /// <summary>Drops the Replace bar and keeps the live book and any failure line.</summary>
    public ICommand DismissReplaceCommand { get; }

    public ICommand AnalyzeCommand { get; }

    public ICommand CancelAnalysisCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand MergeCommand { get; }

    /// <summary>Stages the selected rows for the merge prompt; it never merges by itself.</summary>
    public ICommand StageMergeCommand { get; }

    /// <summary>Merges the rows captured at staging time, once, then clears the prompt.</summary>
    public ICommand ConfirmMergeCommand { get; }

    /// <summary>Drops the staged merge and keeps every row exactly as it stands.</summary>
    public ICommand DismissMergeCommand { get; }

    /// <summary>True while an analysis run owns the worker; gates Analyze and enables Cancel.</summary>
    public bool IsAnalyzing => _workflow.ReadSnapshot().AnalysisInFlight;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Set by the view while a window close is draining the analysis: the settlement keeps its
    /// visible worker-side accounting, but no dialog interrupts the close.
    /// </summary>
    public bool SuppressAnalysisFailures { get; set; }

    /// <summary>Set by the view; returns the picked EPUB path or null when cancelled.</summary>
    public Func<string?>? PickEpubPath { get; set; }

    /// <summary>Raised on the caller's context with a user-visible analysis failure message.</summary>
    public event Action<string>? AnalysisFailed;
}
