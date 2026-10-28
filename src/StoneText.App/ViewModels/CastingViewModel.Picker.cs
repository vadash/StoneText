using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workspace;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>Keeping the role rows, the picker rows, and the mirrored readiness in step with the workflow's cast.</summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    /// <summary>
    /// Rebuilds the role rows from one consistent cast snapshot and re-syncs readiness from that
    /// same read. Called when the workflow's role list changes: after the analysis lands, after
    /// review edits, and on a fresh import. The active role stays the same role where it still
    /// exists; a role that the snapshot no longer holds is never looked up again.
    /// </summary>
    public void RefreshRoles()
    {
        CastSnapshot snapshot = _workflow.ReadSnapshot().Cast;
        // The analysis lands on a background task: without an explicit requery the auto-cast
        // commands' CanExecute (analysis gate) can read a stale answer on the next UIA click.
        CommandManager.InvalidateRequerySuggested();
        // The whole publication is exclusive: the role list, the picker, the readiness mirrors,
        // and the notifications that announce them all come from one snapshot and land as one
        // unit. Monitor is re-entrant, so a binding handler that calls back into the screen on
        // this thread (selection restore, preference edit) simply continues this publication.
        lock (_stateGate)
        {
            (CastRoleKind kind, string? characterId) = _selectedRoleRow is null
                ? default
                : (_selectedRoleRow.Kind, _selectedRoleRow.Role.CharacterId);
            RoleRows.Clear();
            bool firstCharacter = true;
            foreach (CastRoleState state in snapshot.RoleStates)
            {
                CastRole role = state.Role;
                bool isCharacter = role.Kind == CastRoleKind.Character;
                RoleRows.Add(new CastRoleRowViewModel(
                    role, state.Assignment, state.Problem,
                    isCharacter && firstCharacter,
                    (row, preference) => SetPreference(row, preference)));
                if (isCharacter)
                    firstCharacter = false;
            }
            _selectedRoleRow =
                RoleRows.FirstOrDefault(row => row.Kind == kind && row.Role.CharacterId == characterId)
                ?? RoleRows.FirstOrDefault();
            PickerTitle = _selectedRoleRow is null ? "" : $"Voice picker — {_selectedRoleRow.DisplayName}";
            RebuildPickerRowsCore(snapshot);
            SyncFromSnapshotCore(snapshot);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRoleRow)));
            // The lock is a computed read: the screen binds IsEditable on the controls, so the
            // rebuild must publish it whenever the conversion state moved.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditable)));
        }
    }

    /// <summary>
    /// Refresh is the same Catalog operation every time, run by the workflow: it returns whether
    /// a fresh catalog arrived, the last success was kept stale-marked, or nothing could be kept.
    /// The picker always rebuilds from the workflow-held result.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_refreshing || !HasImport)
            return;
        IsRefreshing = true;
        try
        {
            CatalogRefreshResult outcome = await Task.Run(
                () => _workflow.RefreshCatalog(CancellationToken.None)).ConfigureAwait(true);
            _marshal(() =>
            {
                if (outcome.Outcome == CatalogRefreshOutcome.Failed)
                {
                    RefreshFailed?.Invoke($"The voice catalog could not be retrieved: {outcome.FailureMessage}");
                    return;
                }
                if (outcome.Outcome == CatalogRefreshOutcome.KeptStale)
                {
                    IsStale = true;
                    StaleNotice = "The voice catalog could not be refreshed; the list below is the last retrieved catalog. "
                        + outcome.FailureMessage;
                }
                else
                {
                    IsStale = false;
                    StaleNotice = "";
                }
                RebuildPickerRows();
                SyncFromWorkflow();
            });
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Plays the constant preview sentence with one voice through the real Synthesize operation
    /// into the conversion's preview area, then plays the finalized file. The generation counter
    /// is the correlated guard: every replacement and every stop advances it, so a late reply
    /// from a cancelled preview can neither play nor commit anything.
    /// </summary>
    public async Task PreviewAsync(CastingRowViewModel row)
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        if (!book.IsCastEditable || !row.IsAvailable || !book.HasImport)
            return;
        ITtsProvider? provider = _providers.Resolve(row.Reference.Provider);
        if (provider is null)
        {
            _marshal(() => PreviewFailed?.Invoke(
                $"Voice preview failed: no provider is wired for '{row.Reference.Provider}'."));
            return;
        }
        StopPreview();
        int generation = ++_previewGeneration;
        string destination = book.PreviewFile(
            generation, row.VoiceId, provider.Describe().NativeFormat.Container);
        var request = new TtsSynthesisRequest(row.Reference, PreviewSentence, destination);
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        try
        {
            await Task.Run(
                () => provider.Synthesize(request, TtsSynthesisSettings.Default, cancellation.Token),
                cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            DeletePreviewFile(destination);
            return;
        }
        catch (TtsFailedException failure)
        {
            DeletePreviewFile(destination);
            if (generation == _previewGeneration)
                _marshal(() => PreviewFailed?.Invoke($"Voice preview failed: {failure.Message}"));
            return;
        }
        if (generation != _previewGeneration)
        {
            // Late reply from a replaced preview: neither plays nor commits anything.
            DeletePreviewFile(destination);
            return;
        }
        _marshal(() =>
        {
            if (generation != _previewGeneration)
                return;
            try
            {
                _player.Open(destination);
                _player.Play();
                _previewFilePath = destination;
            }
            catch (Exception failure)
            {
                PreviewFailed?.Invoke($"Voice preview playback failed: {failure.Message}");
            }
        });
    }

    /// <summary>
    /// Stops the running preview: cancels the synthesis request, closes the player so the file is
    /// released before its deletion, and deletes the file. Safe when idle.
    /// </summary>
    public void StopPreview()
    {
        _previewGeneration++;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = null;
        string? path = _previewFilePath;
        _previewFilePath = null;
        if (path is null)
            return;
        _player.Close();
        DeletePreviewFile(path);
    }

    /// <summary>
    /// A fresh import owns a new conversion whose preview area starts empty and whose cast and
    /// catalog the workflow already reset; the screen follows: default filters, no picker rows,
    /// and the narrator active again.
    /// </summary>
    public void ResetForNewImport()
    {
        StopPreview();
        lock (_stateGate)
        {
            _isUsAccentEnabled = true;
            _isUkAccentEnabled = true;
            _isOtherAccentsEnabled = false;
            _selectedRow = null;
            IsStale = false;
            StaleNotice = "";
            AutoCastBlockedText = "";
            // Re-entrant by design: the role rebuild takes the same gate and must land as part
            // of this one publication, not as a second, separately ordered one.
            RefreshRoles();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUsAccentEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUkAccentEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOtherAccentsEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
        }
    }

    private void SetPreference(CastRoleRowViewModel row, CastingPreference preference)
    {
        if (!IsEditable || row.Role.CharacterId is null)
            return;
        _workflow.SetCastingPreference(row.Role.CharacterId, preference);
        SyncFromWorkflow();
    }

    /// <summary>
    /// Runs one automatic casting pass synchronously in memory and mirrors its outcome: the
    /// blocked roles become the blocked text, and SyncFromWorkflow picks up the new assignments
    /// and the standing count.
    /// </summary>
    private void RunAutomaticCast(Func<AccentSelection, AutoCastResult> pass)
    {
        AutoCastResult result = pass(new AccentSelection(_isUsAccentEnabled, _isUkAccentEnabled, _isOtherAccentsEnabled));
        AutoCastBlockedText = string.Join(
            Environment.NewLine,
            result.Blocked.Select(block =>
                $"{block.Role.DisplayName}: {block.Reason} Remedies: {string.Join(" ", block.Remedies)}"));
        SyncFromWorkflow();
    }

    private void RestoreSelection()
    {
        CastingRowViewModel? current = Rows.FirstOrDefault(row => row.IsCurrentChoice);
        _selectedRow = current;
        // A refusal can arrive through a container-level selection (mouse on the row body or
        // a UIA Select()): the binding's data path reverts on its own, but the selector skips
        // the container sync for that re-entrant revert, and a raise carrying the equal value
        // is a binding no-op — the refused row keeps its checked box. Two deferred transfers
        // that each differ from the current target value (null, then the restored choice) make
        // the selector re-run both container syncs. Skipped when a newer selection already
        // moved the picker.
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_selectedRow != current)
                return;
            _selectedRow = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
            _selectedRow = current;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
        }));
    }

    /// <summary>
    /// Re-syncs every mirrored value from the workflow without mutating any collection: role
    /// assignments and problems, the readiness status, and the picker's reserved/current flags.
    /// Safe inside selection and preference callbacks, where a rebuild would re-enter the view.
    /// </summary>
    private void SyncFromWorkflow() => SyncFromSnapshot(_workflow.ReadSnapshot().Cast);

    /// <summary>
    /// Re-syncs every mirrored value from one cast snapshot, so the rows, the readiness status,
    /// and the picker flags all describe the same state of the book. Rows are matched to roles by
    /// role identity; a row whose role the snapshot no longer holds is cleared rather than looked
    /// up through the workflow, because that lookup would refuse a role that no longer exists.
    /// </summary>
    private void SyncFromSnapshot(CastSnapshot snapshot)
    {
        // The analysis lands on a background task: without an explicit requery the auto-cast
        // commands' CanExecute (analysis gate) can read a stale answer on the next UIA click.
        CommandManager.InvalidateRequerySuggested();
        lock (_stateGate)
            SyncFromSnapshotCore(snapshot);
    }

    /// <summary>
    /// The state transfer itself, called with <see cref="_stateGate"/> held (or from
    /// <see cref="RefreshRoles"/>, which holds it across the rebuild and this sync together).
    /// </summary>
    private void SyncFromSnapshotCore(CastSnapshot snapshot)
    {
        CastReadiness readiness = snapshot.Readiness;
        foreach (CastRoleRowViewModel row in RoleRows)
        {
            CastRoleState? state = snapshot.StateOf(row.Role);
            row.Sync(state?.Assignment, state?.Problem);
        }
        IsReady = readiness.Complete;
        ReadinessText = readiness.Complete
            ? "The cast is ready."
            : "Not ready: " + string.Join(", ", readiness.Problems.Select(problem => problem.Role.DisplayName));
        int pendingAutoCast = snapshot.PendingAutoCastCount;
        AutoCastCountText = pendingAutoCast == 0
            ? "Auto cast has no characters to fill."
            : $"Auto cast will fill {pendingAutoCast} {(pendingAutoCast == 1 ? "character" : "characters")}.";
        CastRole? activeRole = _selectedRoleRow?.Role;
        CastAssignment? activeAssignment = activeRole is null
            ? null
            : snapshot.StateOf(activeRole)?.Assignment;
        foreach (CastingRowViewModel row in Rows)
        {
            row.IsReservedByOther = activeRole is not null && snapshot.IsReservedByOther(row.Reference, activeRole);
            row.IsCurrentChoice = activeAssignment is not null && activeAssignment.Voice == row.Reference;
        }
    }

    /// <summary>
    /// Rebuilds the picker rows for the active role from one cast snapshot's catalog and roles.
    /// Offered rows pass the accent filter; the active role's own choice and every voice reserved
    /// by another role stay visible even out of filter, and a needed voice the catalog no longer
    /// lists stays as a retained row with its reason — never erased. The active role's current
    /// choice is the selection. The snapshot's roles are matched by identity, so a role the
    /// snapshot does not hold is simply never rendered.
    /// </summary>
    private void RebuildPickerRows() => RebuildPickerRows(_workflow.ReadSnapshot().Cast);

    private void RebuildPickerRows(CastSnapshot snapshot)
    {
        lock (_stateGate)
        {
            RebuildPickerRowsCore(snapshot);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
        }
    }

    /// <summary>
    /// The rebuild itself, called with <see cref="_stateGate"/> held. The selection notification
    /// is raised by the caller after the gate is released, so a handler that re-enters the screen
    /// never deadlocks against its own publication.
    /// </summary>
    private void RebuildPickerRowsCore(CastSnapshot snapshot)
    {
        Rows.Clear();
        TtsCatalogResult? catalog = snapshot.Catalog;
        CastRole? activeRole = _selectedRoleRow?.Role;
        CastRoleState? activeState = activeRole is null ? null : snapshot.StateOf(activeRole);
        if (catalog is not null && activeRole is not null && activeState is not null)
        {
            VoiceReference? ownChoice = activeState.Assignment?.Voice;
            var offered = new List<CastingRowViewModel>();
            var held = new List<CastingRowViewModel>();
            var listed = new HashSet<VoiceReference>();
            foreach (VoiceCatalogRecord record in catalog.Records)
            {
                CastingRowViewModel row = CreateRow(record);
                listed.Add(record.Reference);
                bool reserved = snapshot.IsReservedByOther(record.Reference, activeRole);
                bool own = ownChoice == record.Reference;
                row.IsReservedByOther = reserved;
                row.IsCurrentChoice = own;
                if (PassesAccentFilter(row) || own || reserved)
                {
                    if (PassesAccentFilter(row))
                        offered.Add(row);
                    else
                        held.Add(row);
                }
            }
            // Voices the catalog dropped keep their place: the active role's own choice and
            // any other role's reserved voice stay visible with the reason new use is blocked.
            foreach (CastRoleState holder in snapshot.RoleStates)
            {
                VoiceReference? voice = holder.Assignment?.Voice;
                if (voice is null || listed.Contains(voice))
                    continue;
                bool own = holder.Role.RoleKey == activeRole.RoleKey;
                CastingRowViewModel retained = CreateRetainedRow(voice,
                    own
                        ? "The saved voice is no longer in the service catalog."
                        : $"{voice.VoiceId} is the reserved voice of {holder.Role.DisplayName} and no longer in the service catalog.");
                retained.IsCurrentChoice = own;
                retained.IsReservedByOther = !own;
                held.Add(retained);
            }

            foreach (VoiceGender gender in GenderOrder)
                foreach (CastingRowViewModel row in offered.Where(row => row.Gender == gender))
                    Rows.Add(row);
            foreach (CastingRowViewModel row in held)
                Rows.Add(row);
        }
        _selectedRow = Rows.FirstOrDefault(row => row.IsCurrentChoice);
    }

    private bool PassesAccentFilter(CastingRowViewModel row) => row.Accent switch
    {
        VoiceAccent.Us => _isUsAccentEnabled,
        VoiceAccent.Uk => _isUkAccentEnabled,
        _ => _isOtherAccentsEnabled,
    };

    private CastingRowViewModel CreateRow(VoiceCatalogRecord record)
    {
        // The row command references the row itself; the lambdas run only after assignment.
        CastingRowViewModel row = null!;
        row = new CastingRowViewModel(
            record.Reference, record.DisplayName, record.Gender, record.Accent,
            record.Available, record.ProblemReason, null,
            play: () => _ = PreviewAsync(row),
            canPlay: () => row.IsAvailable && HasImport && IsEditable);
        return row;
    }

    private CastingRowViewModel CreateRetainedRow(VoiceReference voice, string reason)
    {
        // The row command references the row itself; the lambdas run only after assignment.
        CastingRowViewModel row = null!;
        row = new CastingRowViewModel(
            voice, voice.VoiceId, VoiceGender.Unknown, VoiceAccent.Unknown,
            isAvailable: false, problemReason: reason, groupHeaderOverride: "Saved choice",
            play: () => _ = PreviewAsync(row),
            canPlay: () => row.IsAvailable && HasImport && IsEditable);
        return row;
    }

    private void DeletePreviewFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            _marshal(() => PreviewFailed?.Invoke($"Could not delete the preview file: {failure.Message}"));
        }
    }
}
