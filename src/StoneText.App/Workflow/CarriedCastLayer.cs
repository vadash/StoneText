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
    bool UserDropped = false,
    CastAssignment? PreviousAssignment = null,
    bool Stale = false,
    bool Replaced = false)
{
    /// <summary>Whether this row wrote its voice into the cast.</summary>
    internal bool Applied => Voice is not null && DropReason is null && !UserDropped && !Replaced;

    /// <summary>The assignment this row wrote, or null when it wrote none.</summary>
    internal CastAssignment? Assignment =>
        Applied && Voice is { } voice && Provenance is { } provenance
            ? new CastAssignment(voice, provenance)
            : null;

    /// <summary>
    /// The state the Carry-over screen shows for this row, read against the cast snapshot: the
    /// voice stayed as it was, moved to another voice, stayed the user's own choice, or did not
    /// reach the cast. A row with a drop reason or a user drop reads as dropped without ever
    /// consulting the cast, so a lost voice stays lost whatever the cast now holds; otherwise the
    /// cast's own assignment answers, and a role the cast no longer names reads as dropped. The
    /// value is display only and never travels back into the book.
    /// </summary>
    internal CarryOverRowState StateOf(CastSnapshot cast)
    {
        if (Replaced)
            return CarryOverRowState.Replaced;
        if (DropReason is not null || UserDropped)
            return CarryOverRowState.Dropped;
        CastRoleState? state = cast.RoleStates.FirstOrDefault(candidate => candidate.Role.RoleKey == RoleKey);
        return state?.Assignment switch
        {
            null => CarryOverRowState.Dropped,
            { Provenance: VoiceProvenance.Manual } => CarryOverRowState.Yours,
            { } assignment when assignment.Voice == Voice => CarryOverRowState.Kept,
            _ => CarryOverRowState.Moved,
        };
    }
}

/// <summary>
/// The state the Carry-over screen shows for one carried row: the voice stayed as it was, moved to
/// another voice, stayed the user's own choice, or did not reach the cast. The row derives this
/// from the cast for display only, so the value never travels back into the book.
/// </summary>
internal enum CarryOverRowState
{
    Kept,
    Moved,
    Yours,
    Dropped,
    Replaced,
}

/// <summary>
/// One visible row of the carried-cast projection: the carried row in display order and the state
/// it read against the cast snapshot the projection was taken with. The state travels with the row
/// so a display mapping can count and render without re-reading the cast.
/// </summary>
internal sealed record CarriedRowProjection(CarriedCastRow Row, CarryOverRowState State);

/// <summary>
/// The carried-cast projection one snapshot's cast answers: every visible row in display order,
/// counted by outcome, with the hidden rows counted by why they hid. A row that carried no voice,
/// and an automatic row with too few passages to matter, are counted but not shown, because the
/// screen exists to show what changed in the cast and what is at stake in it. A user-dropped row
/// stays listed whatever its stakes, because its Restore must stay reachable.
/// </summary>
internal sealed record CarriedCastProjection(
    int Kept,
    int Moved,
    int Dropped,
    int Yours,
    int Minor,
    int MatchedWithoutVoice,
    IReadOnlyList<CarriedRowProjection> Rows);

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

    /// <summary>
    /// Projects the layer's rows into display order against the cast snapshot: the visible rows
    /// with the state each one reads, counted by outcome, with the hidden rows counted by why they
    /// hid. The projection takes one snapshot and never edits the cast and never reads the picked
    /// document; drop and restore write through the workflow and project again.
    /// </summary>
    internal CarriedCastProjection Project(CastSnapshot cast)
    {
        int minor = 0;
        int matchedWithoutVoice = 0;
        var visible = new List<CarriedCastRow>(Rows.Count);
        foreach (CarriedCastRow row in Rows)
        {
            if (row.Voice is null)
            {
                matchedWithoutVoice++;
                continue;
            }
            if (row.Provenance == VoiceProvenance.Automatic && Stakes(row) <= 2 && !row.UserDropped)
            {
                minor++;
                continue;
            }
            visible.Add(row);
        }

        CarriedCastRow[] ordered = visible
            .OrderByDescending(Stakes)
            .ThenByDescending(row => row.Ambiguous)
            .ThenByDescending(row => row.Band)
            .ThenBy(ThisBookText, StringComparer.Ordinal)
            .ThenBy(PreviousBookText, StringComparer.Ordinal)
            .ThenBy(row => row.RoleKey, StringComparer.Ordinal)
            .ToArray();

        int kept = 0;
        int moved = 0;
        int dropped = 0;
        int yours = 0;
        var rows = new List<CarriedRowProjection>(ordered.Length);
        foreach (CarriedCastRow row in ordered)
        {
            CarryOverRowState state = row.StateOf(cast);
            switch (state)
            {
                case CarryOverRowState.Kept:
                    kept++;
                    break;
                case CarryOverRowState.Moved:
                    moved++;
                    break;
                case CarryOverRowState.Yours:
                    yours++;
                    break;
                case CarryOverRowState.Replaced:
                    yours++;
                    break;
                default:
                    dropped++;
                    break;
            }
            rows.Add(new CarriedRowProjection(row, state));
        }

        return new CarriedCastProjection(kept, moved, dropped, yours, minor, matchedWithoutVoice, rows.ToArray());
    }

    /// <summary>
    /// The stake the ordering reads first: both books' passage counts together, because the count
    /// is what is at stake in the cast for that row.
    /// </summary>
    private static int Stakes(CarriedCastRow row) => row.PassageCount + row.PreviousPassageCount;

    /// <summary>
    /// This book's display line for the row: the name with its passage count, because the count is
    /// the stake the ordering uses. The screen shows this same line, so the ordering tiebreak and
    /// the display can never disagree.
    /// </summary>
    internal static string ThisBookText(CarriedCastRow row) => $"{row.DisplayName} · {row.PassageCount}";

    /// <summary>
    /// The previous book's display line for the row, named the same way as this book's line. The
    /// screen shows this same line, so the ordering tiebreak and the display can never disagree.
    /// </summary>
    internal static string PreviousBookText(CarriedCastRow row) => $"{row.PreviousDisplayName} · {row.PreviousPassageCount}";
}
