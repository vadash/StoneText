namespace StoneText.App.Workflow;

/// <summary>
/// The carry-over source the Book screen attaches to the live book. A source belongs to the import
/// it was picked for and to an unanalyzed book, so a read that settles after a new import or after
/// an analysis finished is dropped silently instead of landing on a book it does not describe.
/// </summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Attaches the picked source to the book it was read for. The write lands only while the
    /// book still holds that conversion and has no analysis; otherwise it is a no-op, which is the
    /// stale read after a new import or the read that outlived its own analysis.
    /// </summary>
    internal void AttachCarryOver(string conversionId, CarryOverSource source)
    {
        bool attached = false;
        _state.Update(facts =>
        {
            if (facts.Import?.ConversionId == conversionId && facts.Analysis is null)
            {
                facts.CarryOver = source;
                attached = true;
            }
        });
        Log.Information(
            "Carry over {BookEvent}: {ConversionId} source {SourceFileName} ({Attached}).",
            "carry-over-attached",
            conversionId,
            source.FileName,
            attached);
    }

    /// <summary>
    /// Drops the carried assignment one row wrote: the cast loses the assignment while the role
    /// still holds the carried voice, the row reads as dropped, and its automatic hint stops
    /// feeding the next randomize pass. A row that is already dropped, a conflict-dropped row, and
    /// a role the layer does not hold are silent no-ops. When a pass has already moved the role to
    /// another voice the cast keeps that voice and only the hint goes, because the drop removes
    /// what the carry-over wrote, not what a later pass decided. No cast round opens, no other
    /// role is touched, and a frozen book takes nothing: this is the screen's own write, so it
    /// publishes the unchanged layer instead of throwing into a binding.
    /// </summary>
    public bool DropCarriedVoice(string roleKey)
    {
        bool dropped = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.CarriedCast is not { } layer)
                return;
            CarriedCastRow? row = layer.Rows.FirstOrDefault(candidate =>
                candidate.RoleKey == roleKey && candidate.Applied);
            if (row is null)
                return;
            // The carried voice, not its provenance, is what a drop removes: a manual choice of
            // that same voice is the carried voice re-adopted, while a voice a pass moved to
            // differs and stays.
            if (facts.Assignments.TryGetValue(roleKey, out CastAssignment? assignment)
                && assignment.Voice == row.Voice)
            {
                facts.Assignments.Remove(roleKey);
            }
            facts.CarriedCast = layer.WithRow(row with { UserDropped = true });
            dropped = true;
        });
        return dropped;
    }

    /// <summary>
    /// Restores a row the user dropped: the assignment the row carried goes back into the cast
    /// with the provenance it had, its note clears, and the row reads as applied again so an
    /// automatic hint returns. A row that is not user-dropped, and a conflict-dropped row, are
    /// silent no-ops, because a conflict row was never the user's to restore. A frozen book takes
    /// nothing, like <see cref="DropCarriedVoice"/>.
    /// </summary>
    public bool RestoreCarriedVoice(string roleKey)
    {
        bool restored = false;
        _state.UpdateIfUnlocked(facts =>
        {
            if (facts.CarriedCast is not { } layer)
                return;
            CarriedCastRow? row = layer.Rows.FirstOrDefault(candidate =>
                candidate.RoleKey == roleKey && candidate.UserDropped);
            if (row is null || row.Voice is not { } voice || row.Provenance is not { } provenance)
                return;
            facts.Assignments[roleKey] = new CastAssignment(voice, provenance);
            facts.CastingNotes.Remove(roleKey);
            facts.CarriedCast = layer.WithRow(row with { UserDropped = false });
            restored = true;
        });
        return restored;
    }
}
