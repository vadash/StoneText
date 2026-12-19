using System.Collections.ObjectModel;
using System.ComponentModel;
using StoneText.App.Analysis;
using StoneText.App.Bootstrap;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>The derived voice picker, its accent selection, and the shared assignability answer.</summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    private string[]? _providerIds;

    // The picker's offer reads pools only; a plan's carried hints never narrow them.
    private static readonly IReadOnlyDictionary<string, VoiceReference> NoCarriedHints =
        new Dictionary<string, VoiceReference>();

    // The columns come from the registry's captured descriptions: one column per provider, in
    // registry order, whether or not the provider can run. The picker therefore has one fixed
    // three-column shape, and an unavailable provider's column is disabled in place. The ids are
    // captured on the first rebuild, which the constructor runs, so a later availability change
    // cannot reorder or add a column under the pointer. A voice whose provider has no column is
    // not offered.
    private string[] ProviderIds =>
        _providerIds ??= [.. _providers.Descriptions.Select(description => description.ProviderId)];

    // The providers the next press skips, by provider id without regard to case. Included until
    // unchecked, one checkbox per provider header band. Volatile: it survives screen hops and
    // refreshes because it lives on this screen, and it dies on ResetForNewImport because a new
    // book owns a new cast. Never persisted, never recasts: a flip only refreshes the cached
    // offer, so rows and assignments never move for it.
    private readonly HashSet<string> _excludedProviders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The providers the next Randomize press and its preview skip. Empty until a header checkbox
    /// is unchecked, so the picker pools stay full by default.
    /// </summary>
    internal IReadOnlySet<string> ExcludedProviders => _excludedProviders;

    /// <summary>Whether the provider's voices join the next press. Every provider joins until unchecked.</summary>
    internal bool IsProviderIncluded(string provider) => !_excludedProviders.Contains(provider);

    /// <summary>
    /// Flips one provider's press membership and refreshes the cached offer's count and blocked
    /// lines. Assignments and rows never move: the offer is a plan for the next press, not a recast.
    /// </summary>
    internal void SetProviderIncluded(string provider, bool included)
    {
        bool changed = included ? _excludedProviders.Remove(provider) : _excludedProviders.Add(provider);
        if (!changed)
            return;
        RefreshRandomizeOffer(_workflow.ReadSnapshot().Cast);
    }

    /// <summary>
    /// Rebuilds the picker's one voice offer from one cast snapshot: every column's female and
    /// male sections are the planner's per-preference eligible pools, narrowed by the display
    /// filters alone, so a role change never changes the rows. The planner owns eligibility
    /// truth (accent, preference, multilingual, ban, reservation); this rebuild only decides
    /// display shape: disabled provider columns stay empty, and the name filter decides which
    /// eligible voices are shown. An excluded voice stays visible when its exclusion is a
    /// display tag (ban, multilingual) or the selected role's own mark (held, reserved,
    /// unavailable), and the role's own held voice is always shown, so the picker never hides
    /// the current choice or the reason it cannot be taken. Each row then carries the selected
    /// role's mark, and the role's current choice is the selection. Without an active role the
    /// same rows are offered for audition only: no mark, no choice, never selectable. The
    /// snapshot's roles are matched by identity, so a role the snapshot does not hold is simply
    /// never rendered.
    /// </summary>
    private void RebuildPickerColumns() => RebuildPickerColumns(_workflow.ReadSnapshot().Cast);

    private void RebuildPickerColumns(CastSnapshot snapshot)
    {
        lock (_stateGate)
            RebuildPickerColumnsCore(snapshot);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedRow)));
    }

    /// <summary>
    /// The rebuild itself, called with <see cref="_stateGate"/> held. The selection notification
    /// is raised by the caller after the gate is released, so a handler that re-enters the screen
    /// never deadlocks against its own publication.
    /// </summary>
    private void RebuildPickerColumnsCore(CastSnapshot snapshot)
    {
        TtsCatalogResult? catalog = snapshot.Catalog;
        CastRole? activeRole = _selectedRoleRow?.Role;
        CastRoleState? activeState = activeRole is null ? null : snapshot.StateOf(activeRole);
        string[] providers = ProviderIds;
        bool[] available = [.. providers.Select(provider => _providers.Description(provider)?.Available == true)];
        var female = providers.Select(_ => new List<CastingRowViewModel>()).ToArray();
        var male = providers.Select(_ => new List<CastingRowViewModel>()).ToArray();
        var unknownGender = providers.Select(_ => new List<CastingRowViewModel>()).ToArray();
        if (catalog is not null)
        {
            AccentSelection accentSelection = AccentSelection;
            HashSet<VoiceReference> eligible = EligibleOffer(catalog, snapshot);
            VoiceReference? ownChoice = activeState?.Assignment?.Voice;
            CastingEligibility.CastVoiceLookup voiceLookup =
                CastingEligibility.CastVoiceLookup.For(snapshot.RoleStates);
            string filter = NameFilter.Trim();
            foreach (VoiceCatalogRecord record in catalog.Records)
            {
                if (ColumnOf(record.Reference.Provider) is not { } index || !available[index])
                    continue;
                if (!CastingEligibility.AccentAllows(accentSelection, record))
                    continue;
                string note = _document.NoteFor(record.Reference) ?? record.Description ?? "";
                string accentLabel = CastingRowViewModel.AccentLabelFor(record.Accent, record.AccentCode);
                if (!NameMatches(record, note, accentLabel, filter))
                    continue;
                CastingRowViewModel row = CreateRow(record);
                SyncRowMark(row, snapshot, activeRole, voiceLookup);
                if (activeRole is not null
                    && !eligible.Contains(record.Reference)
                    && ownChoice != record.Reference
                    && !row.IsBanned
                    && !row.IsMultilingual
                    && record.Age != VoiceAge.Child
                    && row.MarkKind is not VoiceMarkKind.Reserved and not VoiceMarkKind.Unavailable)
                    continue;
                row.IsCurrentChoice = ownChoice == record.Reference;
                if (record.Gender == VoiceGender.Unknown)
                    unknownGender[index].Add(row);
                else if (record.Gender == VoiceGender.Male)
                    male[index].Add(row);
                else
                    female[index].Add(row);
            }
        }

        var built = new List<CastingPickColumnViewModel>(providers.Length);
        for (int index = 0; index < providers.Length; index++)
        {
            string provider = providers[index];
            built.Add(new CastingPickColumnViewModel(
                provider,
                available[index],
                _providers.Description(provider)?.AvailabilityReason,
                [.. female[index], .. unknownGender[index]],
                [.. male[index]],
                IsProviderIncluded(provider),
                included => SetProviderIncluded(provider, included)));
        }
        PickerColumns = built;
        Rows.Clear();
        foreach (CastingPickColumnViewModel column in built)
        {
            foreach (CastingRowViewModel row in column.Female.Rows)
                Rows.Add(row);
            foreach (CastingRowViewModel row in column.Male.Rows)
                Rows.Add(row);
        }
        _selectedRow = Rows.FirstOrDefault(row => row.IsCurrentChoice);
    }

    /// <summary>
    /// The volatile choices one casting action runs under: the accent selection this screen edits,
    /// the document's bans, and the providers the header checkboxes exclude. One instance is built
    /// per action and reused by that action's randomize, preview, or assignment call.
    /// </summary>
    private CastingChoices PassChoices => new(AccentSelection)
    {
        Banned = _document.BannedReferences,
        ExcludedProviders = ExcludedProviders,
    };

    /// <summary>
    /// The picker's own query input, built beside <see cref="PassChoices"/> so the one deliberate
    /// divergence stays visible: the picker keeps excluded providers listed and hand-assignable,
    /// so this pass carries no exclusions while the press and the repair do.
    /// </summary>
    private CastingPass PickerOfferPass(CastSnapshot snapshot) => new(
        AccentSelection,
        _document.BannedReferences,
        ExcludedProviders: null,
        snapshot.Round,
        NoCarriedHints,
        ReservedVoices(snapshot));

    /// <summary>
    /// The planner's eligible voices over this snapshot's catalog: the accent selection this
    /// screen edits, the document's bans, and the fallback voices the snapshot's assignments
    /// reserve, joined across the per-preference pools. The pass carries no excluded providers,
    /// so the picker keeps them listed and hand-assignable while a plan filters them. The pools
    /// are the planner's own answer, so the picker never re-derives eligibility. Child voices
    /// leave every pool, because the pools answer automatic casting; the picker still lists them
    /// for hand assignment, since manual assignment is never eligibility.
    /// </summary>
    private HashSet<VoiceReference> EligibleOffer(TtsCatalogResult catalog, CastSnapshot snapshot)
    {
        IReadOnlyDictionary<CastingPreference, IReadOnlyList<VoiceReference>> offer =
            AutomaticCasting.Offer(catalog, PickerOfferPass(snapshot));
        return [.. offer.Values.SelectMany(pool => pool)];
    }

    /// <summary>
    /// The fallback voices the snapshot holds, consumed as the reservation input to the
    /// planner's offer. A non-fallback holder never reserves, because the plan may repeat an
    /// already-used voice once the unused ones are exhausted.
    /// </summary>
    private static HashSet<VoiceReference> ReservedVoices(CastSnapshot snapshot)
    {
        var reserved = new HashSet<VoiceReference>();
        foreach (CastRoleState state in snapshot.RoleStates)
        {
            if (state.Assignment is { } assignment && CastingEligibility.IsFallbackRole(state.Role))
                reserved.Add(assignment.Voice);
        }
        return reserved;
    }

    /// <summary>
    /// Restates one row's mark and selectability from one snapshot: the shared answer supplies
    /// the mark kind, the holder, the reason, and the refusal, while the catalog's own
    /// availability is the row's display fact. Without an active role the row is audition only,
    /// so it carries no mark and is never selectable.
    /// </summary>
    private void SyncRowMark(
        CastingRowViewModel row,
        CastSnapshot snapshot,
        CastRole? activeRole,
        CastingEligibility.CastVoiceLookup lookup)
    {
        if (activeRole is null)
        {
            row.SetMark(VoiceMark.Eligible);
            row.RefusalReason = null;
            row.IsSelectable = false;
            return;
        }
        CastingEligibility.VoiceVerdict verdict =
            CastingEligibility.Assess(activeRole, row.Reference, snapshot, _providers, lookup);
        row.SetMark(verdict.Mark);
        row.RefusalReason = verdict.Refusal?.Reason;
        row.IsSelectable = row.IsAvailable && row.RefusalReason is null;
    }

    /// <summary>
    /// Whether the record survives the name filter before a row is allocated: the trimmed filter
    /// is empty, or it appears, case-insensitively, in the display name, the accent label, or the
    /// voice note. The fields are the same ones the row would show.
    /// </summary>
    private static bool NameMatches(
        VoiceCatalogRecord record, string note, string accentLabel, string filter) =>
        filter.Length == 0
        || record.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || accentLabel.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || note.Contains(filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>The provider's column, or null when the registry has no column for its id.</summary>
    private int? ColumnOf(string provider)
    {
        for (int index = 0; index < ProviderIds.Length; index++)
        {
            if (ProviderIds[index] == provider)
                return index;
        }
        return null;
    }

    private AccentSelection AccentSelection =>
        new(_isUsAccentEnabled, _isUkAccentEnabled, _isOtherAccentsEnabled);

    private CastingRowViewModel CreateRow(VoiceCatalogRecord record)
    {
        // The row commands reference the row itself; the lambdas run only after assignment.
        CastingRowViewModel row = null!;
        row = new CastingRowViewModel(
            record.Reference, record.DisplayName, record.Gender, record.Accent,
            record.AccentCode,
            record.Available,
            record.Gender == VoiceGender.Unknown
                ? UnknownGenderProblem(record.ProblemReason)
                : record.ProblemReason,
            record.Multilingual,
            _document.IsBanned(record.Reference),
            // The row's seed note is the user's config note; the catalog description fills in
            // until one is written, and an edit then overlays the description like any note.
            _document.NoteFor(record.Reference) ?? record.Description,
            toggleBan: () => ToggleBan(row),
            saveNote: note => SaveNote(row, note),
            play: () => _ = TogglePreviewAsync(row),
            canPlay: () => row.IsPlaying || (row.IsAvailable && !_audition.IsPreparing(row.Reference)),
            select: () => AssignToActiveRole(row),
            canSelect: () => row.IsSelectable && IsEditable);
        row.IsPreparing = _audition.IsPreparing(row.Reference);
        row.IsPlaying = _audition.Playing == row.Reference;
        if (_previewFailures.TryGetValue(record.Reference, out string? failure))
            row.MarkPreviewFailed(failure);
        return row;
    }

    /// <summary>
    /// Writes the opposite of the row's ban to the document, then restates the row and the next
    /// round's offer. A ban moves no assignment, changes no readiness, and starts no recast, so
    /// only the cached offer and the row change; the picker is not rebuilt. A refused write keeps
    /// the row and reports through the screen's one failure line.
    /// </summary>
    private void ToggleBan(CastingRowViewModel row)
    {
        bool banned = !row.IsBanned;
        try
        {
            _document.SetBanned(row.Reference, banned);
        }
        catch (BootstrapFailedException failure)
        {
            ReportFailure(failure.Message);
            return;
        }
        row.SetBanned(banned);
        RefreshRandomizeOffer(_workflow.ReadSnapshot().Cast);
    }

    /// <summary>
    /// Writes the row's trimmed note to the document and restates the row. The name filter reads
    /// the note, so a non-empty filter rebuilds the picker: a new note can join the offer and a
    /// cleared one can leave it. A refused write keeps the row and the editor, and reports.
    /// </summary>
    private bool SaveNote(CastingRowViewModel row, string note)
    {
        try
        {
            _document.SetNote(row.Reference, note);
        }
        catch (BootstrapFailedException failure)
        {
            ReportFailure(failure.Message);
            return false;
        }
        row.SetNote(note);
        if (NameFilter.Trim().Length > 0)
            RebuildPickerColumns();
        return true;
    }

    /// <summary>
    /// Takes the voice for the role through the workflow, which moves it from an automatic holder
    /// and leaves a manual holder visibly unassigned. The repair that relocates a stranded holder
    /// reads the same volatile provider set the next press does, so a steal past an exclusion
    /// never replans the holder back onto an excluded provider. The workflow's fallback reservation
    /// and its role check are the only refusals. A refused take changes nothing and reports its
    /// reason in <see cref="AssignmentProblemText"/>; a successful take clears the previous reason
    /// and, for a static role, remembers the voice in the configuration. A refused remembered write
    /// keeps the assignment and reports through the screen's failure line.
    /// </summary>
    private bool TryAssign(CastRole role, VoiceReference voice)
    {
        try
        {
            _workflow.AssignVoice(role, voice, PassChoices);
        }
        catch (ArgumentException refusal)
        {
            // The guard's exception carries the framework's parameter-name suffix, so the reason
            // is read back from the state that refused: the same shared answer the rows show.
            // A refusal the fresh snapshot cannot reproduce keeps the exception's own message.
            CastSnapshot snapshot = _workflow.ReadSnapshot().Cast;
            AssignmentProblemText = CastingEligibility.Refusal(role, voice, snapshot, _providers)?.Reason
                ?? refusal.Message;
            return false;
        }
        AssignmentProblemText = "";
        if (role.Kind != CastRoleKind.Character || role.IsSystemRole)
            RememberVoice(role, voice);
        return true;
    }

    /// <summary>
    /// Writes a static role's remembered voice and reports a refused write without undoing the
    /// assignment the workflow already made.
    /// </summary>
    private void RememberVoice(CastRole role, VoiceReference voice)
    {
        try
        {
            _document.SetRememberedVoice(role.IsSystemRole ? "system" : role.RoleKey, voice);
        }
        catch (BootstrapFailedException failure)
        {
            ReportFailure(failure.Message);
        }
    }

    private static string UnknownGenderProblem(string? reason) =>
        reason is null ? "Gender unknown" : $"{reason} Gender unknown";
}
