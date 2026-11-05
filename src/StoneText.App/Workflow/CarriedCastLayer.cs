using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// One matched character's outcome from the applied carry-over: the new role and character, the
/// previous row the matcher chose, and the voice that previous row carried with its provenance.
/// The voice stays on a dropped row on purpose, because the screen shows what the book lost; a new
/// character whose previous row held no voice carries neither a voice nor a drop reason. Only an
/// applied row reports an assignment, and only an applied automatic row reports a hint, so a
/// dropped row can never leak into the cast or the next randomize plan. A user-dropped row keeps
/// its voice and provenance so Restore can write the same assignment back; a conflict-dropped row
/// keeps its drop reason and is never restorable.
/// </summary>
internal sealed record CarriedCastRow(
    string RoleKey,
    string CharacterId,
    string DisplayName,
    int PassageCount,
    string PreviousCharacterId,
    string PreviousDisplayName,
    int PreviousPassageCount,
    CarryOverBand Band,
    bool Ambiguous,
    VoiceReference? Voice,
    VoiceProvenance? Provenance,
    string? DropReason,
    bool UserDropped = false)
{
    /// <summary>Whether this row wrote its voice into the cast.</summary>
    internal bool Applied => Voice is not null && DropReason is null && !UserDropped;

    /// <summary>The assignment this row wrote, or null when it wrote none.</summary>
    internal CastAssignment? Assignment =>
        Applied && Voice is { } voice && Provenance is { } provenance
            ? new CastAssignment(voice, provenance)
            : null;
}

/// <summary>
/// The carry-over one successful analysis applied, as one value the book snapshot publishes: the
/// picked file's name and every matched character in analysis order. It describes the applied
/// state, never the source document, so a reader that shows a lost voice reads the same row the
/// cast was built from. <see cref="AutomaticHints"/> is the standing hint the next randomize
/// planner reads: only an applied automatic row carries one, because a dropped row never entered
/// the cast. <see cref="MatchedCount"/> keeps the number of characters the matcher matched even
/// after a manual choice removes rows, so the screen can still tell a source that matched nothing
/// from one whose rows are all gone.
/// </summary>
internal sealed record CarriedCastLayer(
    string SourceFileName,
    IReadOnlyList<CarriedCastRow> Rows,
    int MatchedCount = -1)
{
    /// <summary>The characters matched when the layer was applied, or the current rows when a caller built the layer by hand.</summary>
    internal int MatchCount => MatchedCount < 0 ? Rows.Count : MatchedCount;

    /// <summary>The applied automatic voices keyed by role key, in row order.</summary>
    internal IReadOnlyDictionary<string, VoiceReference> AutomaticHints { get; } = Rows
        .Where(row => row.Applied && row.Provenance == VoiceProvenance.Automatic)
        .ToDictionary(row => row.RoleKey, row => row.Voice!, StringComparer.Ordinal);

    /// <summary>
    /// The layer with one row replaced by role key, or the row appended when the layer holds none
    /// for that role. Rebuilt through the constructor because <see cref="AutomaticHints"/> is
    /// computed from the rows at construction, so a record copy would keep the stale hints.
    /// </summary>
    internal CarriedCastLayer WithRow(CarriedCastRow row)
    {
        var rows = Rows.ToList();
        int index = rows.FindIndex(existing => existing.RoleKey == row.RoleKey);
        if (index < 0)
            rows.Add(row);
        else
            rows[index] = row;
        return new CarriedCastLayer(SourceFileName, rows, MatchCount);
    }

    /// <summary>
    /// The layer without the row for the role, rebuilt through the constructor for the same hint
    /// reason as <see cref="WithRow"/>.
    /// </summary>
    internal CarriedCastLayer WithoutRow(string roleKey) =>
        new(SourceFileName, Rows.Where(row => row.RoleKey != roleKey).ToArray(), MatchCount);
}
