using System.Collections.ObjectModel;
using System.ComponentModel;
using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Phonon;
using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>The four-column voice picker, its accent filter, and the character assignment modal.</summary>
internal sealed partial class CastingViewModel : INotifyPropertyChanged
{
    // The four columns in their fixed order. The provider id plus the gender names the column,
    // and nothing else does: a voice whose provider is neither is not offered.
    private static readonly (string Title, string Provider, VoiceGender Gender)[] ColumnSpecs =
    [
        ("Edge female", EdgeProvider.ProviderId, VoiceGender.Female),
        ("Edge male", EdgeProvider.ProviderId, VoiceGender.Male),
        ("Phonon female", PhononProvider.ProviderId, VoiceGender.Female),
        ("Phonon male", PhononProvider.ProviderId, VoiceGender.Male),
    ];

    /// <summary>
    /// Rebuilds the picker columns for the active role from one cast snapshot's catalog and roles.
    /// The four columns are fixed in provider-then-gender order; the filter narrows every column,
    /// while the active role's own choice and every voice another role holds stay visible even out
    /// of filter. A needed voice the catalog no longer lists stays as a retained row with its
    /// reason, never erased. The active role's current choice is the selection. The snapshot's
    /// roles are matched by identity, so a role the snapshot does not hold is simply never
    /// rendered.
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
        var columns = ColumnSpecs.Select(_ => new List<CastingRowViewModel>()).ToArray();
        // Unknown-gender voices follow the known ones of their provider's female column, because
        // a gender column can only hold a voice whose catalog gender is that gender truthfully.
        var unknownGender = ColumnSpecs.Select(_ => new List<CastingRowViewModel>()).ToArray();
        if (catalog is not null && activeRole is not null && activeState is not null)
        {
            AccentSelection accentFilter = AccentFilter;
            VoiceReference? ownChoice = activeState.Assignment?.Voice;
            var listed = new HashSet<VoiceReference>();
            foreach (VoiceCatalogRecord record in catalog.Records)
            {
                if (ColumnOf(record.Reference.Provider, record.Gender) is not { } index)
                    continue;
                listed.Add(record.Reference);
                CastingRowViewModel row = CreateRow(record);
                SyncHoldFlags(row, snapshot, activeRole);
                row.IsCurrentChoice = ownChoice == record.Reference;
                if (!accentFilter.Allows(row.Accent) && !row.IsCurrentChoice && !row.IsHeldByOther)
                    continue;
                (record.Gender == VoiceGender.Unknown ? unknownGender : columns)[index].Add(row);
            }
            // Voices the catalog dropped keep their place: the active role's own choice and any
            // other role's held voice stay visible with the reason new use is blocked.
            foreach (CastRoleState holder in snapshot.RoleStates)
            {
                VoiceReference? voice = holder.Assignment?.Voice;
                if (voice is null || listed.Contains(voice))
                    continue;
                if (ColumnOf(voice.Provider, VoiceGender.Unknown) is not { } index)
                    continue;
                bool own = holder.Role.RoleKey == activeRole.RoleKey;
                string dropped = own
                    ? "The saved voice is no longer in the service catalog."
                    : $"{voice.VoiceId} is held by {holder.Role.DisplayName} and is no longer in the service catalog.";
                // The provider's declaration outranks the catalog wording: a voice the provider
                // cannot run is unavailable because of the provider, not because the catalog
                // dropped it.
                string reason = _providers.Description(voice.Provider) is { Available: false } description
                    ? description.AvailabilityReason ?? dropped
                    : dropped;
                CastingRowViewModel retained = CreateRetainedRow(voice, reason);
                retained.IsCurrentChoice = own;
                SyncHoldFlags(retained, snapshot, activeRole);
                unknownGender[index].Add(retained);
            }
        }

        var built = new List<CastingPickColumnViewModel>(ColumnSpecs.Length);
        for (int index = 0; index < ColumnSpecs.Length; index++)
        {
            (string title, string provider, _) = ColumnSpecs[index];
            string? unavailableReason = _providers.Description(provider) is { Available: false } description
                ? description.AvailabilityReason
                : null;
            built.Add(new CastingPickColumnViewModel(
                title,
                provider == EdgeProvider.ProviderId,
                [.. columns[index], .. unknownGender[index]],
                unavailableReason));
        }
        PickerColumns = built;
        Rows.Clear();
        foreach (CastingPickColumnViewModel column in built)
            foreach (CastingRowViewModel row in column.Rows)
                Rows.Add(row);
        _selectedRow = Rows.FirstOrDefault(row => row.IsCurrentChoice);
    }

    /// <summary>
    /// Rebuilds the assignment modal's rows from the role rows just rebuilt: characters only, in
    /// the snapshot's role order, which is the order frozen when analysis finished. Called only
    /// from <see cref="RefreshRoles"/>, so an assignment, a filter edit, or a readiness change
    /// never reorders a row under the pointer.
    /// </summary>
    private void RebuildModalRowsCore()
    {
        ModalRows.Clear();
        foreach (CastRoleRowViewModel row in RoleRows)
        {
            if (!row.IsCharacter)
                continue;
            ModalRows.Add(new CastingModalRowViewModel(row, AssignFromModalRow, () => IsEditable));
        }
    }

    /// <summary>
    /// Mirrors one snapshot's assignability onto a row: the shared answer supplies the refusal
    /// reason, which decides selectability, and the hold flag supplies the strike, whatever the
    /// holder's provenance.
    /// </summary>
    private void SyncHoldFlags(CastingRowViewModel row, CastSnapshot snapshot, CastRole? activeRole)
    {
        if (activeRole is null)
        {
            row.IsHeldByOther = false;
            row.RefusalReason = null;
            return;
        }
        row.IsHeldByOther = snapshot.HeldByOther(row.Reference, activeRole);
        row.RefusalReason = VoiceAssignability.Refusal(activeRole, row.Reference, snapshot, _providers)?.Reason;
    }

    /// <summary>The column a voice of this provider and gender belongs to, or null when none does.</summary>
    private static int? ColumnOf(string provider, VoiceGender gender)
    {
        for (int index = 0; index < ColumnSpecs.Length; index++)
        {
            (_, string columnProvider, VoiceGender columnGender) = ColumnSpecs[index];
            if (columnProvider != provider)
                continue;
            // An unknown catalog gender has no truthful gender column, so it goes to the
            // provider's female column and says why in its problem text.
            if (columnGender == gender || (gender == VoiceGender.Unknown && columnGender == VoiceGender.Female))
                return index;
        }
        return null;
    }

    private AccentSelection AccentFilter =>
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
            play: () => _ = PreviewAsync(row),
            canPlay: () => row.IsAvailable && HasImport && IsEditable,
            select: () => AssignToActiveRole(row),
            canSelect: () => row.IsSelectable && IsEditable);
        return row;
    }

    private CastingRowViewModel CreateRetainedRow(VoiceReference voice, string reason)
    {
        // The row commands reference the row itself; the lambdas run only after assignment.
        CastingRowViewModel row = null!;
        row = new CastingRowViewModel(
            voice, voice.VoiceId, VoiceGender.Unknown, VoiceAccent.Unknown,
            isAvailable: false, problemReason: reason,
            play: () => _ = PreviewAsync(row),
            canPlay: () => row.IsAvailable && HasImport && IsEditable,
            select: () => AssignToActiveRole(row),
            canSelect: () => row.IsSelectable && IsEditable);
        return row;
    }

    private static string UnknownGenderProblem(string? reason) =>
        reason is null ? "Gender unknown" : $"{reason} Gender unknown";
}
