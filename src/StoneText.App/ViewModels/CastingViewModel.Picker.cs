using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// Keeping the role rows, the picker columns, the name filter, and the mirrored readiness in step
/// with the workflow's cast. The picker renders the planner's eligible pools; this file keeps
/// only display state (role rows, name filter, mirrored readiness), never eligibility truth.
/// </summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    /// <summary>Whether a live import exists. Without one the screen offers audition only.</summary>
    public bool HasImport => _workflow.ReadSnapshot().HasImport;

    /// <summary>Whether the role list shows its prompt instead of rows: no book is imported.</summary>
    public bool ShowRoleListPrompt => !HasImport;

    /// <summary>The role list's prompt line while no book is imported.</summary>
    // The picker binds this as an instance member, so it stays one.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1822:Mark members as static", Justification = "The view binds this instance property.")]
    public string RoleListPromptText => "Import a book to cast";

    /// <summary>True while a role is active, so the selected-role strip has something to show.</summary>
    public bool HasSelectedRole => _selectedRoleRow is not null;

    /// <summary>
    /// True while the selected-role strip's preference editor applies: the active role is a
    /// character and the cast is editable. False when no role is selected, so the strip can never
    /// show an editor bound through a null selection.
    /// </summary>
    public bool IsSelectedRolePreferenceEditable => _selectedRoleRow?.IsPreferenceEditable == true;

    /// <summary>
    /// The picker's name filter, bound TwoWay to the filter box. It matches case-insensitively on
    /// the voice's display name, its accent label, or its voice note, trimmed, and an empty filter
    /// matches every voice. It narrows the offer alone, so a held or current voice it excludes
    /// leaves the table while the assignment stands and the title names it. It persists until the
    /// user clears it, so a new import never rewrites it.
    /// </summary>
    public string NameFilter
    {
        get => _nameFilter;
        set
        {
            string text = value ?? "";
            if (_nameFilter == text) return;
            _nameFilter = text;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NameFilter)));
            CommandManager.InvalidateRequerySuggested();
            RebuildPickerColumns();
        }
    }

    /// <summary>Clears the name filter; enabled only while it holds text.</summary>
    public ICommand ClearNameFilterCommand { get; }

    /// <summary>
    /// Rebuilds the role rows from one consistent book snapshot and re-syncs readiness from that
    /// same read. Called when the workflow's role list changes: after the analysis lands, after
    /// review edits, and on a fresh import. The active role stays the same role where it still
    /// exists; a role that the snapshot no longer holds is never looked up again. Without an
    /// import the role list stays empty and its prompt stands, while the picker still offers the
    /// held catalog for audition, because a preview needs no book and no role.
    /// </summary>
    public void RefreshRoles()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        CastSnapshot snapshot = book.Cast;
        // The analysis lands on a background task: without an explicit requery the randomize
        // command's CanExecute (offer gate) can read a stale answer on the next UIA click.
        CommandManager.InvalidateRequerySuggested();
        // The whole publication is exclusive: the role list, the picker, the readiness mirrors,
        // and the notifications that announce them all come from one snapshot and land as one
        // unit. Monitor is re-entrant, so a binding handler that calls back into the screen on
        // this thread (selection restore, preference edit) simply continues this publication.
        lock (_stateGate)
        {
            if (book.HasImport)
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
                        role, state.Assignment, CatalogRecordOf(snapshot, state.Assignment?.Voice), state.Problem,
                        isCharacter && firstCharacter,
                        (row, preference) => SetPreference(row, preference),
                        ResetPreference,
                        () => IsEditable));
                    if (isCharacter)
                        firstCharacter = false;
                }
                _selectedRoleRow =
                    RoleRows.FirstOrDefault(row => row.Kind == kind && row.Role.CharacterId == characterId)
                    ?? RoleRows.FirstOrDefault();
            }
            else
            {
                RoleRows.Clear();
                _selectedRoleRow = null;
            }
            RebuildPickerColumnsCore(snapshot);
            SyncFromSnapshotCore(snapshot);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRoleRow)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSelectedRole)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelectedRolePreferenceEditable)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
            // The lock is a computed read: the screen binds IsEditable on the controls, so the
            // rebuild must publish it whenever the conversion state moved. The import facts are
            // computed reads too, and the role prompt follows them.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditable)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAccentSelectionEditable)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasImport)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowRoleListPrompt)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RoleListPromptText)));
        }
    }

    /// <summary>
    /// Refresh reads every held provider's catalog, each provider on its own, through the
    /// workflow. A provider that cannot contribute is reported in <see cref="CatalogProblemText"/>
    /// while the other providers' rows still land, so a partial read stays visible without a
    /// dialog. Only a read with no catalog at all is a failure line, because there is nothing to
    /// keep. The picker always rebuilds from the workflow-held result, so it can never show rows
    /// from a catalog the workflow does not have. A completed read also starts a warm-up pass, so
    /// the cache follows the catalog the picker shows.
    /// </summary>
    public Task RefreshAsync()
    {
        if (_refreshing || !HasImport)
            return Task.CompletedTask;
        CastingFailureText = "";
        return RefreshCoreAsync(requireImport: true);
    }

    /// <summary>
    /// The one automatic read at startup, after the provider availability check: it runs before
    /// any book is imported, so warm-up can fill the cache while the user imports and analyzes.
    /// A locked book refuses the read the same way the manual press does, and a startup read that
    /// is refused starts no warm-up at all; the workflow keeps the catalog it already holds.
    /// </summary>
    public Task StartupRefreshAsync() => _refreshing ? Task.CompletedTask : RefreshCoreAsync(requireImport: false);

    /// <summary>
    /// The read both entry points share. <paramref name="requireImport"/> is the manual press's
    /// gate: without a book there is nothing to refresh, and the workflow's refusal propagates as
    /// it always did. The startup read needs no book and treats a refusal as nothing to do.
    /// </summary>
    private async Task RefreshCoreAsync(bool requireImport)
    {
        if (!requireImport && _workflow.ReadSnapshot().Lock is not null)
            return;
        IsRefreshing = true;
        try
        {
            CatalogRead read;
            try
            {
                read = await Task.Run(
                    () => _workflow.RefreshCatalog(CancellationToken.None)).ConfigureAwait(true);
            }
            catch (InvalidOperationException) when (!requireImport)
            {
                // The book locked between the check and the read: there is nothing to warm.
                return;
            }
            _marshal(() =>
            {
                _catalogRevisions.Clear();
                foreach ((string providerId, string revision) in read.ProviderRevisions)
                    _catalogRevisions[providerId] = revision;
                CatalogProblemText = string.Join(Environment.NewLine, read.ProviderProblems);
                if (read.Catalog is null)
                {
                    // The newest read filled nothing, so it also clears what opening Casting would
                    // warm from.
                    RecordCatalogRead(read);
                    string failure =
                        $"The voice catalog could not be retrieved: {string.Join(Environment.NewLine, read.ProviderProblems)}";
                    ReportFailure(failure);
                    RefreshFailed?.Invoke(failure);
                    return;
                }
                RebuildPickerColumns();
                SyncFromWorkflow();
                if (read.Catalog is { } catalog)
                    _activity?.Note(
                        Activity.ActivityKind.Note,
                        Activity.ActivityScope.Casting,
                        $"Voice catalog refreshed: {catalog.Records.Count} voices.");
                if (read.ProviderProblems.Count > 0)
                    ReportWarning("Some voices could not be refreshed; the last catalog is still in use.");
                RecordCatalogRead(read);
            });
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Plays one voice's fixed-sentence recording through the audition, or a custom voice's
    /// drawn reference clip as-is: a cache hit plays at once without synthesis, a miss shows
    /// Preparing and records it, a miss under the book lock is refused with the lock's reason,
    /// and a voice whose provider cannot run returns silently because the registry's captured
    /// description is the only availability answer.
    /// </summary>
    public Task PreviewAsync(CastingRowViewModel row)
    {
        CastingFailureText = "";
        return _audition.PlayAsync(row.Reference);
    }

    /// <summary>
    /// Stops the running preview: cancels the pending synthesis, closes the player, and clears the
    /// preparing and playing state. The recording stays in the cache, because it is retained
    /// rather than deleted after playback. Safe when idle.
    /// </summary>
    public void StopPreview() => _audition.Stop();

    /// <summary>
    /// A fresh import owns a new conversion whose preview area starts empty and whose cast and
    /// catalog the workflow already reset; the screen follows: the default accent selection, no
    /// excluded provider, no picker rows, and the narrator active again. The name filter is the
    /// user's own narrowing and stays until they clear it, so an import never rewrites it.
    /// </summary>
    public void ResetForNewImport()
    {
        StopPreview();
        lock (_stateGate)
        {
            _isUsAccentEnabled = true;
            _isUkAccentEnabled = true;
            _isOtherAccentsEnabled = false;
            _excludedProviders.Clear();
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
        BookSnapshot book = _workflow.ReadSnapshot();
        CastSnapshot snapshot = book.Cast;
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
    /// Presses Randomize: the workflow plans the next round over every provider the header
    /// checkboxes still include and applies it, and the sync mirrors the new cast, the next
    /// offer, and the blocked roles. Existing assignments stand: the plan only fills what holds
    /// no manual voice.
    /// </summary>
    private void RunRandomize()
    {
        AutoCastResult applied = _workflow.Randomize(PassChoices);
        _activity?.Note(
            Activity.ActivityKind.Note,
            Activity.ActivityScope.Casting,
            $"Randomize filled {applied.FilledCount} of {applied.FilledCount + applied.BlockedCount} characters.");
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
    private void SyncFromWorkflow()
    {
        BookSnapshot book = _workflow.ReadSnapshot();
        SyncFromSnapshot(book.Cast);
    }

    /// <summary>The catalog row a held voice names, or null when the held catalog no longer lists it.</summary>
    private static VoiceCatalogRecord? CatalogRecordOf(CastSnapshot snapshot, VoiceReference? voice) =>
        voice is null
            ? null
            : VoiceFacts.RecordFor(snapshot.Catalog, voice);

    /// <summary>
    /// Re-syncs every mirrored value from one book read's cast snapshot, so the rows, the
    /// readiness status, and the picker flags all describe the same state of the book. Rows are
    /// matched to roles by role identity; a row whose role the snapshot no longer holds is
    /// cleared rather than looked up through the workflow, because that lookup would refuse a
    /// role that no longer exists.
    /// </summary>
    private void SyncFromSnapshot(CastSnapshot snapshot)
    {
        lock (_stateGate)
            SyncFromSnapshotCore(snapshot);
    }

    /// <summary>
    /// Restates the cached next-round offer with its count and blocked lines, and requeries the
    /// press. The plan is a workflow read, so a ban reaches it without rebuilding the picker or
    /// touching an assignment. The analysis lands on a background task, so the explicit requery
    /// keeps the command's CanExecute from reading a stale offer on the next UIA click. One cast
    /// snapshot gates the whole line: while any static role holds no manual voice, the press is
    /// unavailable and the blocked line names exactly the missing rows.
    /// </summary>
    private void RefreshRandomizeOffer(CastSnapshot snapshot)
    {
        CastRole[] missing = [.. snapshot.Roles
            .Where(role => role.Kind != CastRoleKind.Character)
            .Where(role => snapshot.StateOf(role)?.Assignment is not { Provenance: VoiceProvenance.Manual })];
        if (missing.Length > 0)
        {
            _randomizeOffer = null;
            SetPreviewDuration(0);
            RandomizeCountText = "";
            RandomizeBlockedText =
                "Randomize needs a manual voice for " + string.Join(", ", missing.Select(role => role.DisplayName)) + ".";
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        long startedAt = Stopwatch.GetTimestamp();
        RandomizeOffer? offer = _workflow.PreviewRandomize(PassChoices);
        SetPreviewDuration(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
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
        CommandManager.InvalidateRequerySuggested();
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
            row.Sync(state?.Assignment, CatalogRecordOf(snapshot, state?.Assignment?.Voice), state?.Problem);
        }
        IsReady = readiness.Complete;
        ReadinessText = readiness.Complete
            ? "The cast is ready."
            : "Not ready: " + string.Join(", ", readiness.Problems.Select(problem => problem.Role.DisplayName));
        RefreshRandomizeOffer(snapshot);
        CastRole? activeRole = _selectedRoleRow?.Role;
        CastAssignment? activeAssignment = activeRole is null
            ? null
            : snapshot.StateOf(activeRole)?.Assignment;
        CastingEligibility.CastVoiceLookup voiceLookup =
            CastingEligibility.CastVoiceLookup.For(snapshot.RoleStates);
        foreach (CastingRowViewModel row in Rows)
        {
            SyncRowMark(row, snapshot, activeRole, voiceLookup);
            row.IsCurrentChoice = activeAssignment is not null && activeAssignment.Voice == row.Reference;
        }
        RefreshPickerTitle(snapshot);
    }

    /// <summary>
    /// Names the selected role and its current voice in the picker title, and states a fallback
    /// role's scope once above the columns. The title is the only place the current voice is
    /// named when a filter hides its row, so the table itself never moves to find it.
    /// </summary>
    private void RefreshPickerTitle(CastSnapshot snapshot)
    {
        if (_selectedRoleRow is null)
        {
            PickerTitle = "";
            PickerScopeText = "";
            return;
        }
        CastAssignment? assignment = snapshot.StateOf(_selectedRoleRow.Role)?.Assignment;
        PickerTitle = assignment is null
            ? $"Assign a voice — {_selectedRoleRow.DisplayName} · no voice"
            : $"Assign a voice — {_selectedRoleRow.DisplayName} · holds {CatalogRecordOf(snapshot, assignment.Voice)?.DisplayName ?? assignment.Voice.VoiceId}";
        PickerScopeText = CastingEligibility.ScopeText(_selectedRoleRow.Role);
    }

    private string _pickerScopeText = "";

    /// <summary>
    /// The muted role-wide line above the columns while a fallback row is selected: the
    /// gender rule that refuses every other voice, stated once instead of on every row.
    /// </summary>
    public string PickerScopeText
    {
        get => _pickerScopeText;
        private set
        {
            if (_pickerScopeText == value) return;
            _pickerScopeText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PickerScopeText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPickerScope)));
        }
    }

    /// <summary>Whether the picker states a role-wide scope line above its columns.</summary>
    public bool HasPickerScope => _pickerScopeText.Length > 0;
}
