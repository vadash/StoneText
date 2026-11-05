using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// One matched character's outcome from the applied carry-over: the new role and character, the
/// previous row the matcher chose, and the voice that previous row carried with its provenance.
/// The voice stays on a dropped row on purpose, because the screen shows what the book lost; a new
/// character whose previous row held no voice carries neither a voice nor a drop reason. Only an
/// applied row reports an assignment, and only an applied automatic row reports a hint, so a
/// dropped row can never leak into the cast or the next randomize plan.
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
    string? DropReason)
{
    /// <summary>Whether this row wrote its voice into the cast.</summary>
    internal bool Applied => Voice is not null && DropReason is null;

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
/// the cast.
/// </summary>
internal sealed record CarriedCastLayer(
    string SourceFileName,
    IReadOnlyList<CarriedCastRow> Rows)
{
    /// <summary>The applied automatic voices keyed by role key, in row order.</summary>
    internal IReadOnlyDictionary<string, VoiceReference> AutomaticHints { get; } = Rows
        .Where(row => row.Applied && row.Provenance == VoiceProvenance.Automatic)
        .ToDictionary(row => row.RoleKey, row => row.Voice!, StringComparer.Ordinal);
}
