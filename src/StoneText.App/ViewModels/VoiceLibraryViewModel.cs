using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using StoneText.App.Conversion;
using StoneText.App.Phonon;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Voice;
namespace StoneText.App.ViewModels;

/// <summary>
/// The saved-voice list/detail over the shared folder reader: every immediate folder of both
/// provider areas stays visible with its damage, one voice opens as staged metadata plus clip
/// rows (OmniVoice) or metadata only (Phonon), and edits run through the lifecycle save with
/// inline unsaved and conflict bars instead of dialogs. A Phonon detail previews through the
/// shared casting audition; OmniVoice saved clips still play directly on the same player.
/// </summary>
internal sealed class VoiceLibraryViewModel : INotifyPropertyChanged
{
    private readonly VoiceLifecycle _lifecycle;
    private readonly IPreviewPlayer _player;
    private readonly PreviewAudition? _audition;
    private readonly Func<Task> _refreshCatalogAsync;
    private readonly Func<string, bool> _openFolder;
    private readonly Action<string> _copyPath;
    private readonly ObservableCollection<SavedVoiceSummaryViewModel> _voices = [];
    private SavedVoiceViewModel? _selected;
    private Func<Task>? _pendingAction;
    private string _pendingText = "";
    private Task _activeWork = Task.CompletedTask;
    private int _listRequest;
    private int _selectionRequest;
    private bool _isCreationMode;
    private bool _isConflictVisible;
    private string _conflictText = "";
    private string _failureText = "";
    private string _statusText = "";
    private bool _isSaving;
    private SavedVoiceClipViewModel? _playingClip;

    public VoiceLibraryViewModel(
        VoiceLifecycle lifecycle,
        IPreviewPlayer player,
        PreviewAudition? audition = null,
        Func<Task>? refreshCatalogAsync = null,
        Func<string, bool>? openFolder = null,
        Action<string>? copyPath = null)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);
        ArgumentNullException.ThrowIfNull(player);
        _lifecycle = lifecycle;
        _player = player;
        _audition = audition;
        _refreshCatalogAsync = refreshCatalogAsync ?? (() => Task.CompletedTask);
        _openFolder = openFolder ?? OpenInExplorer;
        _copyPath = copyPath ?? (text => System.Windows.Clipboard.SetText(text));
        _player.PlaybackFinished += ClearPlayingHighlight;
        if (_audition is not null)
        {
            _audition.StateChanged += SyncPreviewState;
            _audition.Failed += message => FailureText = message;
        }
        RefreshCommand = new RelayCommand(() => Run(RequestRefreshAsync));
        CreateCommand = new RelayCommand(RequestCreate);
        BackCommand = new RelayCommand(() => Run(RequestBackAsync));
        SaveCommand = new RelayCommand(() => Run(SaveAsync), () => _selected is not null && !_isSaving);
        DiscardCommand = new RelayCommand(() => Run(DiscardAsync), () => _selected?.IsDirty == true);
        UnsavedSaveCommand = new RelayCommand(() => Run(SaveAsync), () => _pendingAction is not null);
        UnsavedDiscardCommand = new RelayCommand(() => Run(DiscardPendingAsync), () => _pendingAction is not null);
        UnsavedCancelCommand = new RelayCommand(CancelPending, () => _pendingAction is not null);
        ConflictReloadCommand = new RelayCommand(() => Run(ReloadAsync), () => _isConflictVisible);
        ConflictOverwriteCommand = new RelayCommand(() => Run(OverwriteAsync), () => _isConflictVisible);
        OpenVoicesFolderCommand = new RelayCommand(OpenVoicesFolder);
        OpenVoiceFolderCommand = new RelayCommand(OpenVoiceFolder, () => _selected is not null);
        CopyVoicePathCommand = new RelayCommand(CopyVoicePath, () => _selected is not null);
        PreviewVoiceCommand = new RelayCommand(() => _ = TogglePreviewAsync(), () => CurrentPreviewReference is not null);
        SelectVoiceCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is SavedVoiceSummaryViewModel row)
                    Run(() => SelectVoiceAsync(row.Provider, row.VoiceId));
            },
            parameter => parameter is SavedVoiceSummaryViewModel);
        PlaySavedClipCommand = new RelayCommand(
            parameter => { if (parameter is string stem) PlayClip(stem); },
            parameter => parameter is string stem && CanPlayClip(stem));
        RemoveSavedClipCommand = new RelayCommand(
            parameter => { if (parameter is string stem) ToggleRemove(stem); },
            parameter => parameter is string stem && CanToggleRemove(stem));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event Action? SavedPreviewStarted;

    /// <summary>The newest queued operation; tests await it after a command runs asynchronously.</summary>
    internal Task ActiveWork => _activeWork;

    /// <summary>Clears the creation highlight before a saved preview starts; set by the shell.</summary>
    public Action? StopCreationPreview { get; set; }

    public IReadOnlyList<SavedVoiceSummaryViewModel> Voices => _voices;

    public SavedVoiceViewModel? SelectedVoice
    {
        get => _selected;
        private set
        {
            if (ReferenceEquals(_selected, value))
                return;
            _selected = value;
            Raise(nameof(SelectedVoice));
            Raise(nameof(IsListVisible));
            Raise(nameof(IsDetailVisible));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsCreationMode
    {
        get => _isCreationMode;
        private set
        {
            if (_isCreationMode == value)
                return;
            _isCreationMode = value;
            Raise(nameof(IsCreationMode));
            Raise(nameof(IsListVisible));
            Raise(nameof(IsDetailVisible));
            Raise(nameof(IsCreationVisible));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsListVisible => !IsCreationMode && SelectedVoice is null;

    public bool IsDetailVisible => !IsCreationMode && SelectedVoice is not null;

    public bool IsCreationVisible => IsCreationMode;

    public bool IsUnsavedPromptVisible => _pendingAction is not null;

    public string UnsavedPromptText => _pendingText.Length == 0
        ? "Unsaved voice edits."
        : _pendingText;

    public bool IsConflictVisible
    {
        get => _isConflictVisible;
        private set
        {
            if (_isConflictVisible == value)
                return;
            _isConflictVisible = value;
            Raise(nameof(IsConflictVisible));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    public string ConflictText
    {
        get => _conflictText;
        private set
        {
            if (_conflictText == value)
                return;
            _conflictText = value;
            Raise(nameof(ConflictText));
        }
    }

    public string FailureText
    {
        get => _failureText;
        private set
        {
            if (_failureText == value)
                return;
            _failureText = value;
            Raise(nameof(FailureText));
            Raise(nameof(HasFailure));
        }
    }

    public bool HasFailure => _failureText.Length > 0;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value)
                return;
            _statusText = value;
            Raise(nameof(StatusText));
            Raise(nameof(HasStatus));
        }
    }

    public bool HasStatus => _statusText.Length > 0;

    public string AreaRoot => _lifecycle.AreaRoot;

    public IReadOnlyList<VoiceGender> GenderOptions { get; } =
        [VoiceGender.Unknown, VoiceGender.Male, VoiceGender.Female];

    public IReadOnlyList<VoiceAccent> AccentOptions { get; } =
        [VoiceAccent.Unknown, VoiceAccent.Us, VoiceAccent.Uk];

    public ICommand RefreshCommand { get; }

    public ICommand CreateCommand { get; }

    public ICommand BackCommand { get; }

    public ICommand SaveCommand { get; }

    public ICommand DiscardCommand { get; }

    public ICommand UnsavedSaveCommand { get; }

    public ICommand UnsavedDiscardCommand { get; }

    public ICommand UnsavedCancelCommand { get; }

    public ICommand ConflictReloadCommand { get; }

    public ICommand ConflictOverwriteCommand { get; }

    public ICommand OpenVoicesFolderCommand { get; }

    public ICommand OpenVoiceFolderCommand { get; }

    public ICommand CopyVoicePathCommand { get; }

    public ICommand PreviewVoiceCommand { get; }

    public ICommand SelectVoiceCommand { get; }

    public ICommand PlaySavedClipCommand { get; }

    public ICommand RemoveSavedClipCommand { get; }

    /// <summary>The Phonon custom voice area, for tests and the shell's manual-copy hint.</summary>
    public string PhononAreaRoot => _lifecycle.PhononAreaRoot;

    /// <summary>True while this screen's shared-audition preview is recording, so the action-bar
    /// button can flip to Stop.</summary>
    public bool IsPreviewPreparing => CurrentPreviewReference is { } voice && _audition?.IsPreparing(voice) == true;

    /// <summary>True while the shared audition plays the open detail's voice.</summary>
    public bool IsPreviewPlaying => _audition?.Playing == CurrentPreviewReference;

    /// <summary>The inline preview line for a Phonon detail; empty for OmniVoice and when idle.</summary>
    public string PreviewStateText
    {
        get
        {
            if (_audition is null || _selected?.IsPhonon != true)
                return "";
            VoiceReference? reference = CurrentPreviewReference;
            if (reference is null)
                return "";
            if (_audition.IsPreparing(reference))
                return "Preparing voice preview...";
            if (_audition.Playing == reference)
                return "Playing voice preview.";
            return "";
        }
    }

    /// <summary>The action-bar button label: Stop while the detail's voice plays, otherwise Preview.</summary>
    public string PreviewButtonLabel => IsPreviewPlaying || IsPreviewPreparing ? "Stop" : "Preview voice";

    private VoiceReference? CurrentPreviewReference =>
        _selected is { IsPhonon: true } detail && detail.CatalogVoiceId is { Length: > 0 } id
            ? new VoiceReference(Phonon.PhononProvider.ProviderId, id)
            : null;

    private void SyncPreviewState()
    {
        Raise(nameof(IsPreviewPlaying));
        Raise(nameof(IsPreviewPreparing));
        Raise(nameof(PreviewStateText));
        Raise(nameof(PreviewButtonLabel));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Previews the open Phonon voice through the shared audition: the fixed sentence,
    /// the normal cache, one press to stop. OmniVoice details have no synth preview.</summary>
    public async Task PreviewVoiceAsync()
    {
        if (_selected?.IsPhonon != true)
            return;
        await TogglePreviewAsync().ConfigureAwait(true);
    }

    private async Task TogglePreviewAsync()
    {
        if (_audition is null || CurrentPreviewReference is not { } reference)
            return;
        if (_audition.Playing == reference || _audition.IsPreparing(reference))
        {
            _audition.Stop();
            return;
        }
        FailureText = "";
        await _audition.PlayAsync(reference).ConfigureAwait(true);
    }

    /// <summary>Reloads every immediate folder of both provider areas off the UI thread; damaged folders stay listed with reasons.</summary>
    public async Task RefreshListAsync()
    {
        int request = Interlocked.Increment(ref _listRequest);
        IReadOnlyList<VoicePackageSummary> summaries =
            await Task.Run(() => _lifecycle.ListSavedVoices()).ConfigureAwait(true);
        if (request != Volatile.Read(ref _listRequest))
            return;
        _voices.Clear();
        foreach (VoicePackageSummary summary in summaries)
            _voices.Add(new SavedVoiceSummaryViewModel(summary));
        Raise(nameof(Voices));
    }

    /// <summary>Schedules a list refresh from a command or shell notification.</summary>
    public void RefreshList() => Run(RefreshListAsync);

    /// <summary>Enters Voice: refreshes the list and leaves creation, keeping any open detail.</summary>
    public void EnterVoice()
    {
        IsCreationMode = false;
        FailureText = "";
        RefreshList();
    }

    /// <summary>Opens one OmniVoice saved voice for staged editing; a dirty detail stages a pending select.</summary>
    public Task SelectVoiceAsync(string voiceId) =>
        SelectVoiceAsync(OmniVoice.OmniVoiceProvider.ProviderId, voiceId);

    /// <summary>Opens one saved voice of the given provider; the folder name is the selection key,
    /// the provider picks the area editor that loads it.</summary>
    public async Task SelectVoiceAsync(string provider, string voiceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        if (_selected?.VoiceId == voiceId && _selected.Provider == provider && !IsCreationMode)
            return;
        if (IsDirty)
        {
            StagePending(
                $"Unsaved edits to '{_selected?.VoiceId ?? voiceId}' are waiting.",
                () => SelectVoiceAsync(provider, voiceId));
            return;
        }
        StopPlayback();
        IsCreationMode = false;
        int request = Interlocked.Increment(ref _selectionRequest);
        await LoadVoiceAsync(provider, voiceId, request).ConfigureAwait(true);
    }

    /// <summary>Switches to the creation surface; a dirty detail stages a pending create.</summary>
    public void RequestCreate()
    {
        if (IsCreationMode)
            return;
        if (IsDirty)
        {
            StagePending("Unsaved voice edits are waiting.", () =>
            {
                RequestCreateCore();
                return Task.CompletedTask;
            });
            return;
        }
        RequestCreateCore();
    }

    /// <summary>Returns to the list; a dirty detail stages a pending back.</summary>
    private async Task RequestBackAsync()
    {
        if (IsCreationMode)
        {
            StopPlayback();
            StopCreationPreview?.Invoke();
            IsCreationMode = false;
            await RefreshListAsync().ConfigureAwait(true);
            return;
        }
        if (_selected is null)
            return;
        if (IsDirty)
        {
            StagePending($"Unsaved edits to '{_selected.VoiceId}' are waiting.", RequestBackAsync);
            return;
        }
        StopPlayback();
        SelectedVoice = null;
        await RefreshListAsync().ConfigureAwait(true);
    }

    /// <summary>Reloads the list; a dirty detail stages a pending refresh.</summary>
    private async Task RequestRefreshAsync()
    {
        if (IsDirty)
        {
            StagePending("Unsaved voice edits are waiting.", async () =>
            {
                await RefreshListAsync().ConfigureAwait(true);
                await ReloadSelectedAsync().ConfigureAwait(true);
            });
            return;
        }
        StopPlayback();
        await RefreshListAsync().ConfigureAwait(true);
        await ReloadSelectedAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Guards leaving Voice: a dirty detail stages a pending leave and refuses the move, so the
    /// shell stays until Save or Discard runs the held action.
    /// </summary>
    public bool TryRequestLeave(Action leave)
    {
        ArgumentNullException.ThrowIfNull(leave);
        if (IsDirty)
        {
            StagePending("Unsaved voice edits are waiting.", () =>
            {
                StopPlayback();
                leave();
                return Task.CompletedTask;
            });
            return false;
        }
        StopPlayback();
        return true;
    }

    /// <summary>Saves the staged detail, refreshes the list and catalog, then runs any pending move.</summary>
    public async Task SaveAsync()
    {
        if (_selected is null || _isSaving)
            return;
        _isSaving = true;
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        try
        {
            VoicePackageEdit edit = _selected.Edit;
            VoicePackageSaveResult result =
                await Task.Run(() => _lifecycle.SaveVoicePackageOnly(edit)).ConfigureAwait(true);
            _lifecycle.SeedSavedVoiceNote(result, edit.Note);
            await AfterSaveAsync(result).ConfigureAwait(true);
        }
        catch (VoicePackageConflictException failure)
        {
            ConflictText = failure.Message;
            IsConflictVisible = true;
        }
        catch (VoicePackageSaveException failure)
        {
            FailureText = failure.Message;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            FailureText = $"The voice '{_selected.VoiceId}' could not be saved: {failure.Message} Retry the save or reload the voice.";
        }
        finally
        {
            _isSaving = false;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Discards staged edits by reloading the current voice from disk.</summary>
    private async Task DiscardAsync()
    {
        if (_selected is null)
            return;
        Func<Task>? pending = DisarmPending();
        StopPlayback();
        IsConflictVisible = false;
        ConflictText = "";
        FailureText = "";
        await ReloadSelectedAsync().ConfigureAwait(true);
        _selected?.MarkClean();
        RaiseDetailDirty();
        if (pending is not null)
            await pending().ConfigureAwait(true);
    }

    /// <summary>Stops saved playback and the shared Phonon preview, and clears the highlight; safe to call twice.</summary>
    public void StopPlayback()
    {
        _audition?.Stop();
        try
        {
            _player.Close();
        }
        catch (Exception)
        {
        }
        ClearPlayingHighlight();
        SyncPreviewState();
    }

    /// <summary>Clears the saved highlight when a creation preview starts; keeps playback open.</summary>
    public void ClearPlayingHighlight()
    {
        if (_playingClip is not null)
        {
            _playingClip.IsPlaying = false;
            _playingClip = null;
        }
        if (_selected is not null)
            foreach (SavedVoiceClipViewModel clip in _selected.Clips)
                clip.IsPlaying = false;
    }

    /// <summary>Plays one saved WAV directly; starting it stops any creation preview and the shared
    /// Phonon preview first, so one audio source runs at a time.</summary>
    public void PlayClip(string stem)
    {
        if (_selected is null || !CanPlayClip(stem))
            return;
        SavedVoiceClipViewModel clip = _selected.Clips.First(item => item.Stem == stem);
        if (clip.WavPath is null)
            return;
        try
        {
            _audition?.Stop();
            _player.Close();
            StopCreationPreview?.Invoke();
            ClearPlayingHighlight();
            _player.Open(clip.WavPath);
            _player.Play();
            clip.IsPlaying = true;
            _playingClip = clip;
            SavedPreviewStarted?.Invoke();
        }
        catch (Exception failure)
        {
            ClearPlayingHighlight();
            FailureText = $"Voice preview failed: {failure.Message}";
        }
    }

    private bool IsDirty => _selected?.IsDirty == true;

    private async Task DiscardPendingAsync()
    {
        if (_selected is null)
        {
            CancelPending();
            return;
        }
        Func<Task>? pending = DisarmPending();
        StopPlayback();
        IsConflictVisible = false;
        ConflictText = "";
        FailureText = "";
        await ReloadSelectedAsync().ConfigureAwait(true);
        _selected?.MarkClean();
        RaiseDetailDirty();
        if (pending is not null)
            await pending().ConfigureAwait(true);
    }

    private void CancelPending() => DisarmPending();

    private async Task ReloadAsync()
    {
        if (_selected is null)
            return;
        StopPlayback();
        await ReloadSelectedAsync().ConfigureAwait(true);
        _selected?.MarkClean();
        IsConflictVisible = false;
        ConflictText = "";
        FailureText = "";
        RaiseDetailDirty();
        await RunPendingAsync().ConfigureAwait(true);
    }

    private async Task OverwriteAsync()
    {
        if (_selected is null || _isSaving)
            return;
        _isSaving = true;
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        try
        {
            VoicePackageEdit edit = _selected.Edit;
            VoicePackageSaveResult result =
                await Task.Run(() => _lifecycle.SaveVoicePackageOnly(edit, overwriteExternalChanges: true))
                    .ConfigureAwait(true);
            _lifecycle.SeedSavedVoiceNote(result, edit.Note);
            IsConflictVisible = false;
            ConflictText = "";
            await AfterSaveAsync(result).ConfigureAwait(true);
        }
        catch (VoicePackageConflictException failure)
        {
            ConflictText = failure.Message;
            IsConflictVisible = true;
        }
        catch (VoicePackageSaveException failure)
        {
            FailureText = failure.Message;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            FailureText = $"The voice '{_selected.VoiceId}' could not be saved: {failure.Message} Retry the save or reload the voice.";
        }
        finally
        {
            _isSaving = false;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task AfterSaveAsync(VoicePackageSaveResult result)
    {
        Debug.Assert(_selected is not null);
        FailureText = "";
        IsConflictVisible = false;
        ConflictText = "";
        await RefreshListAsync().ConfigureAwait(true);
        await ReloadSelectedAsync().ConfigureAwait(true);
        try
        {
            await _refreshCatalogAsync().ConfigureAwait(true);
        }
        catch (Exception failure)
        {
            FailureText = $"Voice saved to '{result.PackageDirectory}' but the casting catalog did not refresh: {failure.Message}"
                + (string.IsNullOrWhiteSpace(result.Warning) ? "" : $" {result.Warning}");
            await RunPendingAsync().ConfigureAwait(true);
            return;
        }
        string saved = _selected!.IsPhonon
            ? $"Saved {_selected.VoiceId}."
            : $"Saved {_selected.VoiceId}: {_selected.UsableClips} of {_selected.TotalClips} clips usable.";
        StatusText = string.IsNullOrWhiteSpace(result.Warning) ? saved : $"{saved} {result.Warning}";
        await RunPendingAsync().ConfigureAwait(true);
    }

    private async Task LoadVoiceAsync(string provider, string voiceId, int selectionRequest)
    {
        try
        {
            VoicePackageEdit edit =
                await Task.Run(() => _lifecycle.LoadSavedVoice(provider, voiceId)).ConfigureAwait(true);
            if (selectionRequest != Volatile.Read(ref _selectionRequest))
                return;
            if (_selected is not null && _selected.VoiceId == voiceId && _selected.Provider == provider)
            {
                _selected.Reload(edit);
            }
            else
            {
                var detail = new SavedVoiceViewModel(edit, RaiseDetailDirty);
                detail.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SavedVoiceViewModel.IsDirty))
                        RaiseDetailDirty();
                };
                SelectedVoice = detail;
            }
            FailureText = "";
            IsConflictVisible = false;
            ConflictText = "";
            RaiseDetailDirty();
        }
        catch (VoicePackageSaveException failure)
        {
            FailureText = failure.Message;
        }
    }

    private async Task ReloadSelectedAsync()
    {
        if (_selected is null)
            return;
        SavedVoiceViewModel selected = _selected;
        try
        {
            VoicePackageEdit fresh = await Task.Run(
                () => _lifecycle.LoadSavedVoice(selected.Provider, selected.VoiceId)).ConfigureAwait(true);
            StopPlaybackForReload();
            selected.Reload(fresh);
            RaiseDetailDirty();
        }
        catch (VoicePackageSaveException failure)
        {
            FailureText = failure.Message;
        }
    }

    private void StopPlaybackForReload()
    {
        _audition?.Stop();
        try
        {
            _player.Close();
        }
        catch (Exception)
        {
        }
        _playingClip = null;
    }

    private void ToggleRemove(string stem)
    {
        if (_selected is null)
            return;
        SavedVoiceClipViewModel? clip = _selected.Clips.FirstOrDefault(item => item.Stem == stem);
        if (clip is null || !clip.CanRemove)
        {
            if (clip is not null && !clip.CanRemove)
                FailureText = $"Keep at least one usable clip: '{stem}' cannot be removed.";
            return;
        }
        bool removing = !clip.IsRemoved;
        clip.RemoveCommand.Execute(null);
        if (removing && ReferenceEquals(_playingClip, clip))
            StopPlayback();
    }

    private bool CanPlayClip(string stem) =>
        _selected is not null
        && _selected.Clips.FirstOrDefault(item => item.Stem == stem) is { } clip
        && clip.CanPlay;

    private bool CanToggleRemove(string stem)
    {
        if (_selected is null)
            return false;
        SavedVoiceClipViewModel? clip = _selected.Clips.FirstOrDefault(item => item.Stem == stem);
        if (clip is null)
            return false;
        if (clip.IsRemoved)
            return true;
        return clip.CanRemove;
    }

    private void OpenVoicesFolder()
    {
        OpenPath(_lifecycle.VoicesRoot);
    }

    private void OpenVoiceFolder()
    {
        if (_selected is null)
            return;
        OpenPath(_selected.FolderPath);
    }

    private void OpenPath(string path)
    {
        bool opened;
        try
        {
            opened = _openFolder(path);
        }
        catch (Exception failure)
        {
            FailureText = $"The folder could not be opened: {failure.Message}";
            return;
        }
        if (!opened)
            FailureText = "The folder could not be opened.";
    }

    private void CopyVoicePath()
    {
        if (_selected is null)
            return;
        try
        {
            _copyPath(_selected.FolderPath);
        }
        catch (Exception failure)
        {
            FailureText = $"The path could not be copied: {failure.Message}";
        }
    }

    private void RequestCreateCore()
    {
        if (IsCreationMode)
            return;
        Interlocked.Increment(ref _selectionRequest);
        StopPlayback();
        SelectedVoice = null;
        IsCreationMode = true;
    }

    /// <summary>
    /// Queues one command's work after the previous operation, so an async save, refresh, or
    /// selection never interleaves its filesystem reads with the UI publication of another.
    /// </summary>
    private Task Run(Func<Task> work)
    {
        Task current = AwaitAfterAsync(_activeWork, work);
        _activeWork = current;
        return current;
    }

    private static async Task AwaitAfterAsync(Task previous, Func<Task> work)
    {
        try
        {
            await previous.ConfigureAwait(true);
        }
        catch (Exception)
        {
        }
        await work().ConfigureAwait(true);
    }

    private void StagePending(string text, Func<Task> action)
    {
        _pendingText = text;
        _pendingAction = action;
        Raise(nameof(IsUnsavedPromptVisible));
        Raise(nameof(UnsavedPromptText));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private async Task RunPendingAsync()
    {
        Func<Task>? pending = DisarmPending();
        if (pending is not null)
            await pending().ConfigureAwait(true);
    }

    /// <summary>
    /// Takes the pending action and hides the unsaved prompt before any awaited work, so Cancel
    /// cannot disarm a reload that is already discarding the staged edits.
    /// </summary>
    private Func<Task>? DisarmPending()
    {
        Func<Task>? pending = _pendingAction;
        _pendingAction = null;
        _pendingText = "";
        Raise(nameof(IsUnsavedPromptVisible));
        Raise(nameof(UnsavedPromptText));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        return pending;
    }

    private void RaiseDetailDirty()
    {
        Raise(nameof(SelectedVoice));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    private static bool OpenInExplorer(string path)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        return true;
    }
}
