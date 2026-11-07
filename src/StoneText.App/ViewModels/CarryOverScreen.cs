using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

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
/// workflow and project again. The rows and their counts come from the layer's own projection, so
/// this record only maps carried rows to display lines.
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
        CarriedCastProjection projection = layer.Project(book.Cast);
        var rows = new List<CarryOverRow>(projection.Rows.Count);
        foreach (CarriedRowProjection projected in projection.Rows)
        {
            CarriedCastRow row = projected.Row;
            CarryOverRowState state = projected.State;
            rows.Add(new CarryOverRow(
                row.RoleKey,
                CarriedCastLayer.ThisBookText(row),
                CarriedCastLayer.PreviousBookText(row),
                MatchTextOf(row.Band),
                row.Ambiguous,
                VoiceTextOf(book, row, state),
                StateTextOf(state),
                CanDrop: state is CarryOverRowState.Kept or CarryOverRowState.Moved or CarryOverRowState.Yours,
                CanRestore: row.UserDropped));
        }

        return new CarryOverScreen(
            projection.Kept,
            projection.Moved,
            projection.Dropped,
            projection.Yours,
            projection.Minor,
            projection.MatchedWithoutVoice,
            rows.ToArray());
    }

    /// <summary>
    /// The one sentence the screen shows under its rows. It names every count the projection keeps
    /// in the order they are reported, so a reader can tell a screen with nothing to show from one
    /// where every match was minor or voiceless.
    /// </summary>
    internal string SummaryText =>
        $"{Kept} kept · {Moved} moved · {Dropped} dropped · {Yours} yours · {Minor} minor · {MatchedWithoutVoice} matched without a voice";

    internal bool IsEmpty => Rows.Count == 0;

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
}
