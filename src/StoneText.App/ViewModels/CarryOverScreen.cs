using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// The state the Carry-over screen shows for one carried row: the voice stayed as it was, moved to
/// another voice, stayed the user's own choice, or did not reach the cast. The screen derives this
/// from the cast for display only, so the value never travels back into the book.
/// </summary>
internal enum CarryOverRowState
{
    Kept,
    Moved,
    Yours,
    Dropped,
}

/// <summary>
/// One row of the Carry-over screen: the role and both books' display lines, the match evidence,
/// the voice to show, the state word, and which of the two actions the row offers. Each book line
/// ends with its passage count, because the count is the stake the ordering uses. The actions are
/// projection values: the screen shows a button, and the view model writes through the workflow.
/// </summary>
internal sealed record CarryOverRow(
    string RoleKey,
    string ThisBookText,
    string PreviousBookText,
    string MatchText,
    bool Ambiguous,
    string VoiceText,
    string StateText,
    bool CanDrop,
    bool CanRestore)
{
    /// <summary>Stable per-role UIA identity, so automation and assistive tools address one row exactly.</summary>
    public string RowAutomationId => $"CarryOverRow:{RoleKey}";

    /// <summary>The row's Drop button identity, so automation addresses one row's action.</summary>
    public string DropAutomationId => $"CarryOverRowDrop:{RoleKey}";

    /// <summary>The row's Restore button identity, so automation addresses one row's action.</summary>
    public string RestoreAutomationId => $"CarryOverRowRestore:{RoleKey}";
}

/// <summary>
/// The Carry-over screen projection: what the applied layer did to the cast, counted by outcome and
/// ordered so the largest stakes read first. It takes one snapshot and never edits the cast and
/// never reads the picked document; the view model's drop and restore commands write through the
/// workflow and project again. A row that carried no voice, and an automatic row with too few
/// passages to matter, are counted but not shown, because the screen exists to show what changed
/// in the cast and what is at stake in it. A user-dropped row stays listed whatever its stakes,
/// because its Restore must stay reachable.
/// </summary>
internal sealed record CarryOverScreen(
    int Kept,
    int Moved,
    int Dropped,
    int Yours,
    int Minor,
    int MatchedWithoutVoice,
    IReadOnlyList<CarryOverRow> Rows)
{
    /// <summary>
    /// Projects one book snapshot into the screen. A null layer means no analysis carried a voice
    /// into this book yet, so it reads as zeros instead of an absent screen.
    /// </summary>
    internal static CarryOverScreen From(BookSnapshot book)
    {
        if (book.CarriedCast is not { } layer)
            return new CarryOverScreen(0, 0, 0, 0, 0, 0, []);

        int minor = 0;
        int matchedWithoutVoice = 0;
        var visible = new List<CarriedCastRow>(layer.Rows.Count);
        foreach (CarriedCastRow row in layer.Rows)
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
        var rows = new List<CarryOverRow>(ordered.Length);
        foreach (CarriedCastRow row in ordered)
        {
            CarryOverRowState state = StateOf(book, row);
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
                default:
                    dropped++;
                    break;
            }
            rows.Add(new CarryOverRow(
                row.RoleKey,
                ThisBookText(row),
                PreviousBookText(row),
                MatchTextOf(row.Band),
                row.Ambiguous,
                VoiceTextOf(book, row, state),
                StateTextOf(state),
                CanDrop: state is CarryOverRowState.Kept or CarryOverRowState.Moved or CarryOverRowState.Yours,
                CanRestore: row.UserDropped));
        }

        return new CarryOverScreen(kept, moved, dropped, yours, minor, matchedWithoutVoice, rows.ToArray());
    }

    /// <summary>
    /// The one sentence the screen shows under its rows. It names every count the projection keeps
    /// in the order they are reported, so a reader can tell a screen with nothing to show from one
    /// where every match was minor or voiceless.
    /// </summary>
    internal string SummaryText =>
        $"{Kept} kept · {Moved} moved · {Dropped} dropped · {Yours} yours · {Minor} minor · {MatchedWithoutVoice} matched without a voice";

    internal bool IsEmpty => Rows.Count == 0;

    private static CarryOverRowState StateOf(BookSnapshot book, CarriedCastRow row)
    {
        if (row.DropReason is not null || row.UserDropped)
            return CarryOverRowState.Dropped;
        CastRoleState? state = book.Cast.RoleStates.FirstOrDefault(candidate => candidate.Role.RoleKey == row.RoleKey);
        return state?.Assignment switch
        {
            null => CarryOverRowState.Dropped,
            { Provenance: VoiceProvenance.Manual } => CarryOverRowState.Yours,
            { } assignment when assignment.Voice == row.Voice => CarryOverRowState.Kept,
            _ => CarryOverRowState.Moved,
        };
    }

    private static string VoiceTextOf(BookSnapshot book, CarriedCastRow row, CarryOverRowState state)
    {
        if (state == CarryOverRowState.Dropped)
            return "—";
        VoiceReference voice = row.Voice!;
        VoiceCatalogRecord? record = book.Catalog?.Records.FirstOrDefault(candidate => candidate.Reference == voice);
        return VoiceDisplay.ProviderVoiceName(voice, record);
    }

    private static string StateTextOf(CarryOverRowState state) => state switch
    {
        CarryOverRowState.Kept => "kept",
        CarryOverRowState.Moved => "moved",
        CarryOverRowState.Yours => "yours",
        _ => "dropped",
    };

    private static string MatchTextOf(CarryOverBand band) => band switch
    {
        CarryOverBand.Exact => "exact",
        CarryOverBand.Alias => "alias",
        CarryOverBand.Partial => "partial",
        _ => "none",
    };

    private static int Stakes(CarriedCastRow row) => row.PassageCount + row.PreviousPassageCount;

    private static string ThisBookText(CarriedCastRow row) => $"{row.DisplayName} · {row.PassageCount}";

    private static string PreviousBookText(CarriedCastRow row) => $"{row.PreviousDisplayName} · {row.PreviousPassageCount}";
}
