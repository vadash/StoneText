using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>Keeping the role rows, the picker columns, and the mirrored readiness in step with the workflow's cast.</summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    /// <summary>
    /// Rebuilds the role rows and the modal rows from one consistent cast snapshot and re-syncs
    /// readiness from that same read. Called when the workflow's role list changes: after the
    /// analysis lands, after review edits, and on a fresh import. The active role stays the same
    /// role where it still exists; a role that the snapshot no longer holds is never looked up
    /// again.
    /// </summary>
    public void RefreshRoles()
    {
        CastSnapshot snapshot = _workflow.ReadSnapshot().Cast;
        // The analysis lands on a background task: without an explicit requery the randomize
        // command's CanExecute (offer gate) can read a stale answer on the next UIA click.
        CommandManager.InvalidateRequerySuggested();
        // The whole publication is exclusive: the role list, the modal list, the picker, the
        // readiness mirrors, and the notifications that announce them all come from one snapshot
        // and land as one unit. Monitor is re-entrant, so a binding handler that calls back into
        // the screen on this thread (selection restore, preference edit) simply continues this
        // publication.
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
                    role, state.Assignment, state.Problem, state.Fallback,
                    isCharacter && firstCharacter,
                    (row, preference) => SetPreference(row, preference),
                    ResetPreference,
                    AssignFromRole,
                    () => IsEditable));
                if (isCharacter)
                    firstCharacter = false;
            }
            _selectedRoleRow =
                RoleRows.FirstOrDefault(row => row.Kind == kind && row.Role.CharacterId == characterId)
                ?? RoleRows.FirstOrDefault();
            PickerTitle = _selectedRoleRow is null ? "" : $"Assign a voice — {_selectedRoleRow.DisplayName}";
            // The modal is the character list, so it moves only when the role list does: the
            // order is the frozen analysis order, and an assignment cannot reorder it.
            RebuildModalRowsCore();
            RebuildPickerColumnsCore(snapshot);
            SyncFromSnapshotCore(snapshot);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRoleRow)));
            // The lock is a computed read: the screen binds IsEditable on the controls, so the
            // rebuild must publish it whenever the conversion state moved.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditable)));
        }
        // A frozen cast can be inspected but not randomized, so an open assignment closes with it.
        if (!IsEditable)
            SetAssignmentModalOpen(false);
    }

    /// <summary>
    /// Refresh reads every held provider's catalog, each provider on its own, through the
    /// workflow. A provider that cannot contribute is reported in <see cref="CatalogProblemText"/>
    /// while the other providers' rows still land, so a partial read stays visible without a
    /// dialog. Only a read with no catalog at all is a dialog, because there is nothing to keep.
    /// The picker always rebuilds from the workflow-held result, so it can never show rows from a
    /// catalog the workflow does not have.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_refreshing || !HasImport)
            return;
        IsRefreshing = true;
        try
        {
            CatalogRead read = await Task.Run(
                () => _workflow.RefreshCatalog(CancellationToken.None)).ConfigureAwait(true);
            _marshal(() =>
            {
                CatalogProblemText = string.Join(Environment.NewLine, read.ProviderProblems);
                if (read.Catalog is null)
                {
                    RefreshFailed?.Invoke(
                        $"The voice catalog could not be retrieved: {string.Join(Environment.NewLine, read.ProviderProblems)}");
                    return;
                }
                RebuildPickerColumns();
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
    /// into the conversion's preview area, then plays the finalized file. A voice whose provider
    /// cannot run is never previewed: the registry's captured provider description is the one
    /// availability answer, so the screen computes no rule of its own. The generation counter
    /// is the correlated guard: every replacement and every stop advances it, so a late reply
    /// from a cancelled preview can neither play nor commit anything.
    /// </summary>
    public async Task PreviewAsync(CastingRowViewModel row)
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        if (!book.IsCastEditable || !row.IsAvailable || !book.HasImport)
            return;
        if (_providers.Description(row.Reference.Provider) is { Available: false })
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
    /// no open assignment, and the narrator active again.
    /// </summary>
    public void ResetForNewImport()
    {
        StopPreview();
        SetAssignmentModalOpen(false);
        lock (_stateGate)
        {
            _isUsAccentEnabled = true;
            _isUkAccentEnabled = true;
            _isOtherAccentsEnabled = false;
            _selectedRow = null;
            RandomizeBlockedText = "";
            CatalogProblemText = "";
            // Re-entrant by design: the role rebuild takes the same gate and must land as part
            // of this one publication, not as a second, separately ordered one.
            RefreshRoles();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUsAccentEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUkAccentEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOtherAccentsEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
        }
    }

    private bool SetPreference(CastRoleRowViewModel row, CastingPreference preference)
    {
        if (!IsEditable || row.Role.CharacterId is null)
            return false;
        _workflow.SetCastingPreference(row.Role.CharacterId, preference);
        SyncFromWorkflow();
        return true;
    }

    /// <summary>
    /// Clears one role's user pick and lands the evidence's preference on the row in the same
    /// publication the rest of the screen reads, so a reset never shows a half-updated cast.
    /// </summary>
    private void ResetPreference(CastRoleRowViewModel row)
    {
        if (!IsEditable || row.Role.CharacterId is null)
            return;
        _workflow.SetCastingPreference(row.Role.CharacterId, null);
        CastSnapshot snapshot = _workflow.ReadSnapshot().Cast;
        CastRoleState? state = snapshot.StateOf(row.Role);
        if (state is not null)
        {
            row.ShowPreference(
                state.Role.Preference ?? CastingPreference.Unrestricted,
                state.Role.PreferenceSource);
        }
        SyncFromSnapshot(snapshot);
    }

    /// <summary>
    /// Presses Randomize: the workflow plans the next round and applies it, and the sync mirrors
    /// the new cast, the next offer, and the blocked roles.
    /// </summary>
    private void RunRandomize()
    {
        _workflow.Randomize(AccentFilter);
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
    /// assignments and problems, the readiness status, and the picker's held/current flags.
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
        // The analysis lands on a background task: without an explicit requery the randomize
        // command's CanExecute (offer gate) can read a stale answer on the next UIA click.
        CommandManager.InvalidateRequerySuggested();
        lock (_stateGate)
            SyncFromSnapshotCore(snapshot);
    }

    /// <summary>
    /// The state transfer itself, called with <see cref="_stateGate"/> held (or from
    /// <see cref="RefreshRoles"/>, which holds it across the rebuild and this sync together). It
    /// also refreshes the cached offer for the next press, so the count text, the blocked text,
    /// and the command gate all describe the same round the workflow would open.
    /// </summary>
    private void SyncFromSnapshotCore(CastSnapshot snapshot)
    {
        CastReadiness readiness = snapshot.Readiness;
        foreach (CastRoleRowViewModel row in RoleRows)
        {
            CastRoleState? state = snapshot.StateOf(row.Role);
            row.Sync(state?.Assignment, state?.Problem, state?.Fallback);
        }
        IsReady = readiness.Complete;
        ReadinessText = readiness.Complete
            ? "The cast is ready."
            : "Not ready: " + string.Join(", ", readiness.Problems.Select(problem => problem.Role.DisplayName));
        RandomizeOffer? offer = _workflow.PreviewRandomize(AccentFilter);
        _randomizeOffer = offer;
        RandomizeCountText = offer is null
            ? ""
            : offer.Changes
                ? $"Randomize will fill {offer.Plan.FilledCount} {(offer.Plan.FilledCount == 1 ? "role" : "roles")}."
                : "Randomize would change nothing.";
        RandomizeBlockedText = offer is null
            ? ""
            : string.Join(
                Environment.NewLine,
                offer.Plan.Blocked.Select(block =>
                    $"{block.Role.DisplayName}: {block.Reason} Remedies: {string.Join(" ", block.Remedies)}"));
        CastRole? activeRole = _selectedRoleRow?.Role;
        CastAssignment? activeAssignment = activeRole is null
            ? null
            : snapshot.StateOf(activeRole)?.Assignment;
        foreach (CastingRowViewModel row in Rows)
        {
            SyncHoldFlags(row, snapshot, activeRole);
            row.IsCurrentChoice = activeAssignment is not null && activeAssignment.Voice == row.Reference;
        }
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
