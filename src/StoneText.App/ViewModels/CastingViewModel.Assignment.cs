using System.Collections.ObjectModel;
using System.ComponentModel;
using StoneText.App.Analysis;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>The derived voice picker, its accent selection, and the shared assignability answer.</summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    private (string Provider, VoiceGender Gender)[]? _columnKeys;

    // The columns come from the registry's captured descriptions: one female and one male column
    // per provider, in registry order, whether or not the provider can run. The picker therefore
    // has one fixed shape, and an unavailable provider's columns are disabled in place. They are
    // captured on the first rebuild, which the constructor runs, so a later availability change
    // cannot reorder or add a column under the pointer. A voice whose provider has no key is not
    // offered.
    private (string Provider, VoiceGender Gender)[] ColumnKeys =>
        _columnKeys ??=
        [
            .. _providers.Descriptions
                .SelectMany(description => new (string, VoiceGender)[]
                {
                    (description.ProviderId, VoiceGender.Female),
                    (description.ProviderId, VoiceGender.Male),
                }),
        ];

    /// <summary>
    /// Rebuilds the picker columns from one cast snapshot's catalog and roles. The columns are
    /// derived from the registry's captured descriptions: one female and one male column per
    /// provider, in registry order, so an unavailable provider keeps its disabled columns. The
    /// accent selection and the name filter narrow every column, while the active role's own choice
    /// and every voice another role holds stay visible even out of filter. A needed voice the
    /// catalog no longer lists stays as a retained row with its reason, never erased. The active
    /// role's current choice is the selection. Without an active role the same catalog rows are
    /// offered for audition only: they carry no current choice and no hold, and they are never
    /// selectable, because a click has no role to assign to. The snapshot's roles are matched by
    /// identity, so a role the snapshot does not hold is simply never rendered.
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
        (string Provider, VoiceGender Gender)[] keys = ColumnKeys;
        // The registry's captured description is the one availability answer, both for a column's
        // enabled state and for whether a catalog record may be offered at all.
        bool[] available = [.. keys.Select(key => _providers.Description(key.Provider)?.Available == true)];
        var columns = keys.Select(_ => new List<CastingRowViewModel>()).ToArray();
        // Unknown-gender voices follow the known ones of their provider's female column, because
        // a gender column can only hold a voice whose catalog gender is that gender truthfully.
        var unknownGender = keys.Select(_ => new List<CastingRowViewModel>()).ToArray();
        if (catalog is not null)
        {
            AccentSelection accentSelection = AccentSelection;
            VoiceReference? ownChoice = activeState?.Assignment?.Voice;
            var listed = new HashSet<VoiceReference>();
            foreach (VoiceCatalogRecord record in catalog.Records)
            {
                if (ColumnOf(record.Reference.Provider, record.Gender) is not { } index || !available[index])
                    continue;
                listed.Add(record.Reference);
                CastingRowViewModel row = CreateRow(record);
                SyncHoldFlags(row, snapshot, activeRole);
                row.IsCurrentChoice = ownChoice == record.Reference;
                row.FilterNoteText = FilterNoteFor(row, snapshot, activeRole);
                // A kept row is the active role's own choice or another role's held voice, so both
                // filters leave it visible however they are set.
                bool kept = row.IsCurrentChoice || row.IsHeldByOther;
                if (!accentSelection.Allows(row.Accent) && !kept)
                    continue;
                if (!NameMatches(row) && !kept)
                    continue;
                (record.Gender == VoiceGender.Unknown ? unknownGender : columns)[index].Add(row);
            }
            // Voices the catalog dropped keep their place: the active role's own choice and any
            // other role's held voice stay visible with the reason new use is blocked.
            if (activeRole is not null)
            {
                foreach (CastRoleState holder in snapshot.RoleStates)
                {
                    VoiceReference? voice = holder.Assignment?.Voice;
                    if (voice is null || listed.Contains(voice))
                        continue;
                    // A voice whose provider has no column, or whose provider cannot run, is not
                    // offered at all: the provider's declaration outranks the catalog wording, and
                    // its reason reaches the user through the catalog notice and cast readiness.
                    if (ColumnOf(voice.Provider, VoiceGender.Unknown) is not { } index || !available[index])
                        continue;
                    bool own = holder.Role.RoleKey == activeRole.RoleKey;
                    string reason = own
                        ? "The saved voice is no longer in the service catalog."
                        : $"{voice.VoiceId} is held by {holder.Role.DisplayName} and is no longer in the service catalog.";
                    CastingRowViewModel retained = CreateRetainedRow(voice, reason);
                    retained.IsCurrentChoice = own;
                    SyncHoldFlags(retained, snapshot, activeRole);
                    unknownGender[index].Add(retained);
                }
            }
        }

        var built = new List<CastingPickColumnViewModel>(keys.Length);
        for (int index = 0; index < keys.Length; index++)
        {
            (string provider, VoiceGender gender) = keys[index];
            built.Add(new CastingPickColumnViewModel(
                provider,
                gender,
                available[index],
                _providers.Description(provider)?.AvailabilityReason,
                [.. columns[index], .. unknownGender[index]]));
        }
        PickerColumns = built;
        Rows.Clear();
        foreach (CastingPickColumnViewModel column in built)
            foreach (CastingRowViewModel row in column.Rows)
                Rows.Add(row);
        _selectedRow = Rows.FirstOrDefault(row => row.IsCurrentChoice);
    }

    /// <summary>
    /// Mirrors one snapshot's assignability onto a row: the shared answer supplies the refusal
    /// reason, the hold flag supplies the strike, whatever the holder's provenance, and the
    /// catalog's availability plus the refusal decide selectability. Without an active role the
    /// row is audition only, so it holds no state and is never selectable.
    /// </summary>
    private void SyncHoldFlags(CastingRowViewModel row, CastSnapshot snapshot, CastRole? activeRole)
    {
        if (activeRole is null)
        {
            row.HeldByText = "";
            row.IsHeldByOther = false;
            row.RefusalReason = null;
            row.IsSelectable = false;
            return;
        }
        bool heldByOther = snapshot.HeldByOther(row.Reference, activeRole);
        row.HeldByText = heldByOther ? HolderName(snapshot, activeRole, row.Reference) ?? "" : "";
        row.IsHeldByOther = heldByOther;
        row.RefusalReason = VoiceAssignability.Refusal(activeRole, row.Reference, snapshot, _providers)?.Reason;
        row.IsSelectable = row.IsAvailable && row.RefusalReason is null;
    }

    /// <summary>
    /// Whether the row survives the name filter: the trimmed filter is empty, or it appears,
    /// case-insensitively, in the display name or the accent label.
    /// </summary>
    private bool NameMatches(CastingRowViewModel row)
    {
        string filter = NameFilter.Trim();
        return filter.Length == 0
            || row.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || row.AccentLabel.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The reason a row stayed visible although the name filter excludes it, or empty when it
    /// matches. The active role's own choice outranks a hold, so a row kept for both reasons
    /// reports the stronger one.
    /// </summary>
    private string FilterNoteFor(CastingRowViewModel row, CastSnapshot snapshot, CastRole? activeRole)
    {
        if (NameMatches(row))
            return "";
        if (row.IsCurrentChoice)
            return "Kept because it is the selected role's voice.";
        if (row.IsHeldByOther
            && activeRole is not null
            && HolderName(snapshot, activeRole, row.Reference) is { } holder)
            return $"Held by {holder}; kept despite the name filter.";
        return "";
    }

    private static string? HolderName(CastSnapshot snapshot, CastRole activeRole, VoiceReference voice) =>
        snapshot.RoleStates
            .FirstOrDefault(state => state.Role.RoleKey != activeRole.RoleKey && state.Assignment?.Voice == voice)
            ?.Role.DisplayName;

    /// <summary>The column a voice of this provider and gender belongs to, or null when none does.</summary>
    private int? ColumnOf(string provider, VoiceGender gender)
    {
        for (int index = 0; index < ColumnKeys.Length; index++)
        {
            (string columnProvider, VoiceGender columnGender) = ColumnKeys[index];
            if (columnProvider != provider)
                continue;
            // An unknown catalog gender has no truthful gender column, so it goes to the
            // provider's female column and says why in its problem text.
            if (columnGender == gender || (gender == VoiceGender.Unknown && columnGender == VoiceGender.Female))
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
            record.Available,
            record.Gender == VoiceGender.Unknown
                ? UnknownGenderProblem(record.ProblemReason)
                : record.ProblemReason,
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

    private CastingRowViewModel CreateRetainedRow(VoiceReference voice, string reason)
    {
        // The row commands reference the row itself; the lambdas run only after assignment.
        CastingRowViewModel row = null!;
        row = new CastingRowViewModel(
            voice, voice.VoiceId, VoiceGender.Unknown, VoiceAccent.Unknown,
            isAvailable: false, problemReason: reason,
            play: () => _ = TogglePreviewAsync(row),
            canPlay: () => row.IsPlaying || (row.IsAvailable && !_audition.IsPreparing(row.Reference)),
            select: () => AssignToActiveRole(row),
            canSelect: () => row.IsSelectable && IsEditable);
        row.IsPreparing = _audition.IsPreparing(row.Reference);
        row.IsPlaying = _audition.Playing == row.Reference;
        return row;
    }

    private static string UnknownGenderProblem(string? reason) =>
        reason is null ? "Gender unknown" : $"{reason} Gender unknown";
}
