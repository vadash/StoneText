using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using Serilog;
using StoneText.App.Speech;
using StoneText.App.Stt;
using StoneText.App.Voice;

namespace StoneText.App.ViewModels;

/// <summary>One transcript commit: the flat row index and the verbatim text the row holds.</summary>
internal sealed record VoiceTranscriptEdit(int Index, string Text);

/// <summary>
/// One voice save request the composition root runs for one speaker group: the held merged
/// source, that group's kept clips in review order with their golden flags and ordered pieces,
/// and the voice identity fields. Slice C assembles each clip from its piece list.
/// </summary>
internal sealed record VoiceSaveArguments(
    string SourcePath,
    IReadOnlyList<VoicePackageClip> KeptClips,
    string Name,
    VoiceGender Gender,
    VoiceAccent Accent,
    string Note);

/// <summary>
/// The Voice screen: the unnumbered helper screen beside Settings. It merges a drop into one
/// temporary review source, transcribes it through the slice-A delegate, packs speaker-labeled
/// words into ranked 5-9 second clip groups, and publishes one header per visible speaker with
/// its own Save. Row commands act on the flat review rows; group Saves act on their own kept
/// pieces. The pool survives every Save, and a new drop replaces it.
/// </summary>
internal sealed class VoiceViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly string[] AudioExtensions = [".mp3", ".wav", ".m4a", ".ogg", ".flac"];

    /// <summary>
    /// The audio allow-list as the one picker filter the view hands to the OS dialog, so the
    /// test and the dialog read the same words instead of two copies of them.
    /// </summary>
    public static string AudioFileFilter { get; } =
        "Chapter audio (*.mp3;*.wav;*.m4a;*.ogg;*.flac)|*.mp3;*.wav;*.m4a;*.ogg;*.flac|All files (*.*)|*.*";

    private static readonly ILogger Log = Serilog.Log.ForContext<VoiceViewModel>();

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>> _transcribe;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>>? _merge;
    private readonly VoicePackingSettings _packing;
    private readonly IPreviewPlayer _player;
    private readonly Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? _save;
    private readonly VoiceClipReview _review = new();
    private readonly ObservableCollection<VoiceSpeakerGroupViewModel> _groups = [];
    private readonly ObservableCollection<VoiceClipRowViewModel> _clipRows = [];
    private readonly CancellationTokenSource _disposal = new();
    private VoiceSourcePool? _pool;
    private VoiceClipRowViewModel? _playingRow;
    private Task _voiceSave = Task.CompletedTask;

    private IReadOnlyList<string> _sourcePaths = [];
    private string? _voiceSourcePath;
    private string _voiceFailureText = "";
    private string _voiceStageText = "";
    private bool _isTranscribing;
    private bool _isSaving;
    private int _generation;

    /// <summary>
    /// Builds the screen: <paramref name="transcribe"/> runs the merged-source transcription,
    /// <paramref name="player"/> plays row spans, <paramref name="save"/> writes one speaker's
    /// kept pieces as one package, <paramref name="merge"/> builds the temporary review pool
    /// from a drop in drop order, and <paramref name="packing"/> holds the piece and rank
    /// tunables. A null merge keeps the single-path test seam; production always passes the
    /// lifecycle pool delegate.
    /// </summary>
    public VoiceViewModel(
        Func<string, CancellationToken, Task<IReadOnlyList<SttProtocol.SttWord>>> transcribe,
        IPreviewPlayer player,
        Func<VoiceSaveArguments, CancellationToken, Task<VoicePackageSaveResult>>? save = null,
        Func<IReadOnlyList<string>, CancellationToken, Task<VoiceSourcePool>>? merge = null,
        VoicePackingSettings? packing = null)
    {
        _transcribe = transcribe;
        _player = player;
        _save = save;
        _merge = merge;
        _packing = packing ?? new VoicePackingSettings();
        _player.PlaybackFinished += ClearPlayingRow;
        _player.OpenFailed += OnPreviewFailed;
        ToggleVoiceKeepCommand = new RelayCommand(
            parameter => ToggleKeep(RowIndex(parameter)),
            _ => _clipRows.Count > 0);
        SetVoiceGoldenCommand = new RelayCommand(
            parameter => SetGolden(RowIndex(parameter)),
            parameter => ValidRow(RowIndex(parameter)));
        PlayVoiceClipCommand = new RelayCommand(
            parameter => PlayRow(RowIndex(parameter)),
            parameter => ValidRow(RowIndex(parameter)) && HasVoiceSource);
        CommitVoiceTranscriptCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is VoiceTranscriptEdit edit)
                    CommitTranscript(edit.Index, edit.Text);
            },
            parameter => parameter is VoiceTranscriptEdit edit && ValidRow(edit.Index));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The held merged review source, or null before any accepted drop.</summary>
    public string? VoiceSourcePath
    {
        get => _voiceSourcePath;
        private set
        {
            if (_voiceSourcePath == value) return;
            _voiceSourcePath = value;
            Raise(nameof(VoiceSourcePath));
            Raise(nameof(VoiceSourceName));
            Raise(nameof(HasVoiceSource));
        }
    }

    /// <summary>The dropped file names in drop order, or the held file's name before a merge.</summary>
    public string VoiceSourceName => _voiceSourcePath is null
        ? ""
        : _sourcePaths.Count > 0
            ? string.Join(", ", _sourcePaths.Select(Path.GetFileName))
            : Path.GetFileName(_voiceSourcePath);

    /// <summary>Whether a merged voice source is held.</summary>
    public bool HasVoiceSource => _voiceSourcePath is not null;

    /// <summary>
    /// The Voice screen's one non-modal failure line. Empty means no line; every refusal names
    /// the audio allow-list.
    /// </summary>
    public string VoiceFailureText
    {
        get => _voiceFailureText;
        private set
        {
            if (_voiceFailureText == value) return;
            _voiceFailureText = value;
            Raise(nameof(VoiceFailureText));
            Raise(nameof(HasVoiceFailure));
        }
    }

    /// <summary>Whether the Voice failure line shows.</summary>
    public bool HasVoiceFailure => _voiceFailureText.Length > 0;

    /// <summary>The live merge, transcription, or packing stage; empty while idle.</summary>
    public string VoiceStageText
    {
        get => _voiceStageText;
        private set
        {
            if (_voiceStageText == value) return;
            _voiceStageText = value;
            Raise(nameof(VoiceStageText));
            Raise(nameof(HasVoiceStage));
        }
    }

    /// <summary>Whether the stage line names the current phase.</summary>
    public bool HasVoiceStage => _voiceStageText.Length > 0;

    /// <summary>Whether a merge or transcription run is active, from accept until its rows land or it fails.</summary>
    public bool IsTranscribing
    {
        get => _isTranscribing;
        private set
        {
            if (_isTranscribing == value) return;
            _isTranscribing = value;
            Raise(nameof(IsTranscribing));
        }
    }

    /// <summary>Whether a group save run is active.</summary>
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (_isSaving == value) return;
            _isSaving = value;
            Raise(nameof(IsSaving));
        }
    }

    /// <summary>How many review rows are kept across every group.</summary>
    public int KeptCount => _review.KeptCount;

    /// <summary>Whether any group holds its golden star.</summary>
    public bool HasGolden => _review.HasGolden;

    /// <summary>How many groups hold a golden star.</summary>
    public int GoldenCount => _review.GoldenCount;

    /// <summary>Whether any speaker group can save.</summary>
    public bool CanSaveVoice => _groups.Any(group => group.CanSave);

    /// <summary>The visible speaker groups in rank order; empty before the first packing.</summary>
    public IReadOnlyList<VoiceSpeakerGroupViewModel> SpeakerGroups => _groups;

    /// <summary>The flat review rows across every visible group.</summary>
    public IReadOnlyList<VoiceClipRowViewModel> ClipRows => _clipRows;

    /// <summary>
    /// The one line that notes speakers the top and minimum filters hid. Empty when every
    /// speaker is visible. Hidden speakers stay in the source; the note never implies deletion.
    /// </summary>
    public string HiddenSpeakersNote => _review.HiddenSpeakers == 0
        ? ""
        : $"{_review.HiddenSpeakers} speaker(s) hidden: outside the top {_packing.TopSpeakers} or under {_packing.MinClipsPerSpeaker} clips. They stay in the pool.";

    /// <summary>Whether the hidden-speaker note shows.</summary>
    public bool HasHiddenSpeakers => _review.HiddenSpeakers > 0;


    /// <summary>The in-flight voice save, for tests to await; completed when idle.</summary>
    internal Task VoiceSave => _voiceSave;

    /// <summary>The gender choices the group headers offer; the catalog never infers these.</summary>
    public IReadOnlyList<VoiceGender> VoiceGenderOptions { get; } =
        [VoiceGender.Unknown, VoiceGender.Male, VoiceGender.Female];

    /// <summary>The accent choices the group headers offer; the catalog never infers these.</summary>
    public IReadOnlyList<VoiceAccent> VoiceAccentOptions { get; } =
        [VoiceAccent.Unknown, VoiceAccent.Us, VoiceAccent.Uk];

    /// <summary>Toggles the row's Keep box; the group's star follows the review rule.</summary>
    public ICommand ToggleVoiceKeepCommand { get; }

    /// <summary>Moves the group's golden star to the row and keeps it.</summary>
    public ICommand SetVoiceGoldenCommand { get; }

    /// <summary>Plays the row's pieces in order with their 300 ms joins; failures land on the Voice line.</summary>
    public ICommand PlayVoiceClipCommand { get; }

    /// <summary>Commits the row's transcript verbatim; it never re-runs transcription.</summary>
    public ICommand CommitVoiceTranscriptCommand { get; }

    /// <summary>Raised with the save result and the packaged note after one group's save lands.</summary>
    public event Action<Voice.VoicePackageSaveResult, string>? SaveCompleted;

    /// <summary>Raised with the same message the Voice line shows.</summary>
    public event Action<string>? FailureRecorded;

    /// <summary>
    /// The one Voice ingress gate, shared by the drop and the browse command. One or more
    /// allow-listed files are accepted in drop order; any other payload is refused with the
    /// allow-list line and keeps the held pool.
    /// </summary>
    internal static string? RefusalFor(IReadOnlyList<string> paths) =>
        paths.Count == 0 || paths.Any(path => !IsAudio(path)) ? Refusal : null;

    /// <summary>
    /// Holds the accepted source and runs its merge, transcription, and packing to completion:
    /// the stage line tracks the run, and the ranked speaker groups replace the review. A merge
    /// failure, transcription failure, or empty packing lands on the Voice line with zero rows.
    /// </summary>
    internal Task AcceptForReviewAsync(string path) => AcceptForReviewAsync([path]);

    internal async Task AcceptForReviewAsync(IReadOnlyList<string> paths)
    {
        if (paths is null || paths.Count == 0)
            return;
        DisposePool();
        VoiceSourcePath = null;
        _sourcePaths = paths;
        Log.Information("Voice review batch started with {Count} file(s).", paths.Count);
        Log.Debug("Voice review batch sources: {Files}.", string.Join(", ", paths));
        VoiceFailureText = "";
        ClearRows();
        int generation = ++_generation;
        IsTranscribing = true;
        string path = paths[0];
        var batchStarted = Stopwatch.StartNew();
        try
        {
            if (_merge is not null)
            {
                VoiceStageText = "Merging dropped audio.";
                VoiceSourcePool pool = await _merge(paths, _disposal.Token).ConfigureAwait(true);
                if (generation != _generation)
                {
                    Log.Debug("Voice review superseded after merge; discarding {Merged}.", pool.MergedPath);
                    pool.Dispose();
                    return;
                }
                _pool = pool;
                path = pool.MergedPath;
                Log.Debug("Voice review merged {Count} file(s) to {Merged}.", paths.Count, pool.MergedPath);
            }
            else if (paths.Count > 1)
            {
                Fail("Merging several files needs the voice launch facts.");
                return;
            }

            VoiceSourcePath = path;
            VoiceStageText = "Transcribing chapter audio.";
            IReadOnlyList<SttProtocol.SttWord> words = await _transcribe(path, _disposal.Token).ConfigureAwait(true);
            if (generation != _generation)
            {
                Log.Debug("Voice review superseded after transcription; discarding {Words} word(s).", words.Count);
                return;
            }
            VoiceStageText = "Packing speaker clips.";
            VoicePackingResult packed = VoiceClipPacker.Pack(words, _packing);
            if (generation != _generation)
                return;
            if (packed.TotalSpeakers == 0)
            {
                Fail("The transcription held no reviewable speaker clips; nothing to review.");
                return;
            }
            _review.SetPacking(packed);
            PublishGroups();
            VoiceStageText = "";
            Log.Information(
                "Voice review batch completed in {Elapsed:0.0} s: {Words} word(s), {Groups} speaker group(s), {Hidden} hidden, {Files} file(s).",
                batchStarted.Elapsed.TotalSeconds,
                words.Count,
                packed.Groups.Count,
                packed.HiddenSpeakers,
                paths.Count);
        }
        catch (OperationCanceledException)
        {
            Log.Information("Voice review batch cancelled with {Count} file(s).", paths.Count);
            Log.Debug("Voice review batch sources: {Files}.", string.Join(", ", paths));
            VoiceStageText = "";
        }
        catch (Exception failure)
        {
            if (generation == _generation)
                Fail($"Voice transcription failed: {failure.Message}", failure);
        }
        finally
        {
            if (generation == _generation)
                IsTranscribing = false;
        }
    }

    /// <summary>
    /// Discards the temporary pool and its review rows. Leaving the Voice screen and a new
    /// accepted drop both call this, so no temporary source outlives the screen.
    /// </summary>
    internal void DiscardSource()
    {
        _generation++;
        IsTranscribing = false;
        DisposePool();
        _sourcePaths = [];
        VoiceSourcePath = null;
        VoiceStageText = "";
        ClearRows();
    }

    internal Task SaveGroupAsync(VoiceSpeakerGroupViewModel group)
    {
        _voiceSave = RunGroupSaveAsync(group, _disposal.Token);
        return _voiceSave;
    }

    private async Task RunGroupSaveAsync(VoiceSpeakerGroupViewModel group, CancellationToken window)
    {
        if (!group.CanSave || VoiceSourcePath is null || _isSaving || _save is null)
            return;
        List<VoicePackageClip> kept = group.Group.Rows
            .Where(row => row.IsKept)
            .OrderBy(row => row.Index)
            .Select((row, index) => new VoicePackageClip(
                index, row.Start, row.Duration, row.Transcript, row.IsGolden, row.Clip.Pieces))
            .ToList();
        if (kept.Count < 2 || !group.Group.HasGolden)
            return;
        var arguments = new VoiceSaveArguments(
            VoiceSourcePath, kept, group.Name.Trim(), group.Gender, group.Accent, group.Note);
        IsSaving = true;
        group.IsSaving = true;
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        Log.Information("Voice save started for {Name} with {Clips} clip(s).", arguments.Name, kept.Count);
        Log.Debug("Voice save source for {Name}: {Source}", arguments.Name, arguments.SourcePath);
        var saveStarted = Stopwatch.StartNew();
        try
        {
            // The await captures the caller's context, so the stage and failure lines publish
            // where the save started, the way the transcription path publishes its rows.
            Voice.VoicePackageSaveResult result = await _save(arguments, window).ConfigureAwait(true);
            Log.Information(
                "Voice save completed {Name} to {Package} with {Clips} clip(s) in {Elapsed:0.0} s.",
                arguments.Name,
                result.PackageDirectory,
                kept.Count,
                saveStarted.Elapsed.TotalSeconds);
            VoiceFailureText = "";
            VoiceStageText = string.IsNullOrWhiteSpace(result.Warning)
                ? $"Saved {arguments.Name}: {kept.Count} clips."
                : $"Saved {arguments.Name}: {kept.Count} clips. {result.Warning}";
            SaveCompleted?.Invoke(result, arguments.Note);

        }
        catch (OperationCanceledException)
        {
            // User cancellation is not a failure and writes no log line.
        }
        catch (VoicePackageSaveException failure)
        {
            VoiceStageText = "";
            Log.Warning(failure, "Voice save refused for {Name}: {Message}", arguments.Name, failure.Message);
            Refuse(failure.Message);
        }
        catch (Exception failure)
        {
            VoiceStageText = "";
            Log.Error(failure, "Voice save failed for {Name}: {Message}", arguments.Name, failure.Message);
            Refuse(failure.Message);
        }
        finally
        {
            IsSaving = false;
            group.IsSaving = false;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    internal void Refuse(string message)
    {
        VoiceFailureText = message;
        FailureRecorded?.Invoke(message);
    }

    /// <summary>
    /// Reports a completed voice file move on the stage line, clearing any failure line.
    /// Success records no failure, so the bottom line keeps the last real failure.
    /// </summary>
    internal void ReportStage(string message)
    {
        VoiceFailureText = "";
        VoiceStageText = message;
    }

    internal void CancelTranscription() => _disposal.Cancel();

    private void ToggleKeep(int index)
    {
        if (!ValidRow(index))
            return;
        _review.SetKeep(index, !_review.Rows[index].IsKept);
        PublishGroups();
    }

    private void SetGolden(int index)
    {
        if (!ValidRow(index))
            return;
        _review.SetGolden(index);
        PublishGroups();
    }

    private void CommitTranscript(int index, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ValidRow(index))
            return;
        _review.EditTranscript(index, text);
        PublishGroups();
    }

    /// <summary>Clears the saved-voice highlight before a creation preview starts; set by the shell.</summary>
    internal Action? StopSavedPreview { get; set; }

    /// <summary>Raised after a creation preview starts, so the saved list can clear its highlight.</summary>
    internal event Action? CreationPreviewStarted;

    /// <summary>Stops creation playback and clears the highlight; safe to call twice.</summary>
    internal void StopPlayback()
    {
        try
        {
            _player.Close();
        }
        catch (Exception)
        {
        }
        ClearPlayingHighlight();
    }

    /// <summary>Clears the creation highlight when a saved preview starts; keeps playback open.</summary>
    internal void ClearPlayingHighlight() => ClearPlayingRow();

    private void PlayRow(int index)
    {
        if (!ValidRow(index) || VoiceSourcePath is null)
            return;
        VoiceClipRow row = _review.Rows[index];
        try
        {
            IReadOnlyList<VoicePiece> pieces = row.Clip.Pieces;
            var spans = new PreviewSpan[pieces.Count];
            for (int piece = 0; piece < pieces.Count; piece++)
                spans[piece] = new PreviewSpan(pieces[piece].Start, pieces[piece].Duration);
            _player.Close();
            StopSavedPreview?.Invoke();
            ClearPlayingRow();
            _player.Open(VoiceSourcePath, spans);
            _player.Play();
            if (_playingRow is not null)
                _playingRow.IsPlaying = false;
            _playingRow = _clipRows[index];
            _playingRow.IsPlaying = true;
            CreationPreviewStarted?.Invoke();
        }
        catch (Exception failure)
        {
            ClearPlayingRow();
            Refuse($"Voice preview failed: {failure.Message}");
        }
    }

    private void ClearPlayingRow()
    {
        if (_playingRow is null)
            return;
        _playingRow.IsPlaying = false;
        _playingRow = null;
    }

    /// <summary>
    /// A preview failure is the Voice line's, but only while this screen's row is the one the
    /// player holds; a casting preview reuses the same player and reports through its own path.
    /// The pool stays because a failed audition never destroys review work.
    /// </summary>
    private void OnPreviewFailed(string message)
    {
        if (_playingRow is null)
            return;
        ClearPlayingRow();
        Refuse($"Voice preview failed: {message}");
    }

    private void PublishGroups()
    {
        if (!_groups.Select(group => group.Group.Speaker).SequenceEqual(
                _review.Groups.Select(group => group.Speaker), StringComparer.Ordinal))
        {
            _groups.Clear();
            foreach (VoiceClipGroup group in _review.Groups)
                _groups.Add(new VoiceSpeakerGroupViewModel(group, SaveGroupAsync));
        }

        _clipRows.Clear();
        foreach (VoiceSpeakerGroupViewModel group in _groups)
        {
            var rows = new List<VoiceClipRowViewModel>(group.Group.Rows.Count);
            foreach (VoiceClipRow row in group.Group.Rows)
            {
                var rowModel = new VoiceClipRowViewModel(row);
                rows.Add(rowModel);
                _clipRows.Add(rowModel);
            }
            group.SetRows(rows);
        }

        _playingRow = null;
        Raise(nameof(SpeakerGroups));
        Raise(nameof(ClipRows));
        Raise(nameof(KeptCount));
        Raise(nameof(HasGolden));
        Raise(nameof(GoldenCount));
        Raise(nameof(CanSaveVoice));
        Raise(nameof(HiddenSpeakersNote));
        Raise(nameof(HasHiddenSpeakers));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void ClearRows()
    {
        _review.SetPacking(new VoicePackingResult([], 0, 0));
        PublishGroups();
    }

    private void DisposePool()
    {
        _pool?.Dispose();
        _pool = null;
    }

    private void Fail(string message, Exception? failure = null)
    {
        ClearRows();
        VoiceStageText = "";
        if (failure is null)
            Log.Error("Voice review failed: {Message}", message);
        else
            Log.Error(failure, "Voice review failed: {Message}", message);
        Refuse(message);
    }

    private bool ValidRow(int index) => index >= 0 && index < _review.Rows.Count;

    private static int RowIndex(object? parameter) => parameter is int index ? index : -1;

    private static bool IsAudio(string path) =>
        AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string Refusal =>
        "Drop one or more chapter audio files (mp3, wav, m4a, ogg, flac); other files cannot build a voice.";

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
}
