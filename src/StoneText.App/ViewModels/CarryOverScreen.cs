using StoneText.App.Speech;
using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>One pending review row with both books' names, stakes, evidence, and voice.</summary>
internal sealed record CarryOverRow(
    string RoleKey,
    string ThisBookText,
    string PreviousBookText,
    string MatchText,
    bool Ambiguous,
    string VoiceText,
    string StateText,
    bool CanDrop,
    bool CanRestore,
    int SharedPassages,
    string EvidenceText,
    string ConflictText,
    bool IsCertain,
    bool CanSelect,
    bool Selected)
{
    /// <summary>Stable per-role UIA identity, so automation and assistive tools address one row exactly.</summary>
    public string RowAutomationId => $"CarryOverRow:{RoleKey}";

    /// <summary>The row's legacy Drop button identity while the applied-layer view migrates.</summary>
    public string DropAutomationId => $"CarryOverRowDrop:{RoleKey}";

    /// <summary>The row's legacy Restore button identity while the applied-layer view migrates.</summary>
    public string RestoreAutomationId => $"CarryOverRowRestore:{RoleKey}";
}

/// <summary>The pending Carry-over screen projection, with conditional Certain and Uncertain groups.</summary>
internal sealed record CarryOverScreen(
    int Selected,
    int Certain,
    int Uncertain,
    int MinorHidden,
    bool Pending,
    IReadOnlyList<CarryOverRow> Rows,
    IReadOnlyList<CarryOverRow> CertainRows,
    IReadOnlyList<CarryOverRow> UncertainRows)
{
    internal static CarryOverScreen From(BookSnapshot book)
    {
        if (book.CarryOverReview is not { } review)
        {
            return new CarryOverScreen(0, 0, 0, 0, false, [], [], []);
        }

        CarryOverCandidate[] visible = review.Candidates
            .Where(candidate => candidate.Eligible || candidate.ImportantUnmatched)
            .ToArray();
        CarryOverRow[] certain = visible.Where(candidate => candidate.IsCertain).Select(Row).ToArray();
        CarryOverRow[] uncertain = visible.Where(candidate => !candidate.IsCertain).Select(Row).ToArray();
        CarryOverRow[] rows = [.. certain, .. uncertain];
        return new CarryOverScreen(
            review.SelectedCount,
            certain.Length,
            uncertain.Length,
            review.MinorHiddenCount,
            review.Pending,
            rows,
            certain,
            uncertain);

        CarryOverRow Row(CarryOverCandidate candidate) => new(
            candidate.CharacterId.Length == 0
                ? $"source:{candidate.SourceCharacterId}"
                : candidate.CharacterId,
            candidate.ImportantUnmatched ? "—" : $"{candidate.DisplayName} · {candidate.PassageCount}",
            $"{candidate.SourceDisplayName} · {candidate.SourcePassageCount}",
            MatchTextOf(candidate),
            candidate.Ambiguous,
            VoiceTextOf(book, candidate.Voice),
            candidate.Applied ? "applied" : candidate.Stale ? "stale" : "pending",
            CanDrop: false,
            CanRestore: false,
            candidate.SharedPassages,
            candidate.Evidence,
            candidate.ConflictReason ?? "",
            candidate.IsCertain,
            candidate.CanSelect,
            candidate.Selected);
    }

    internal string SummaryText =>
        $"{Selected} selected · {Certain} certain · {Uncertain} uncertain · {MinorHidden} minor hidden · {(Pending ? "pending" : "not pending")}";

    internal bool IsEmpty => Rows.Count == 0;
    internal bool HasCertain => CertainRows.Count > 0;
    internal bool HasUncertain => UncertainRows.Count > 0;
    internal int Kept => Certain;
    internal int Moved => Rows.Count - Certain - Uncertain;

    private static string MatchTextOf(CarryOverCandidate candidate) => candidate.MatchBand switch
    {
        CarryOverBand.Exact => "exact display name",
        CarryOverBand.Alias => "distinctive alias",
        _ => "unmatched",
    };

    private static string VoiceTextOf(BookSnapshot book, VoiceReference? voice)
    {
        if (voice is null)
            return "—";
        VoiceCatalogRecord? record = book.Catalog?.Records.FirstOrDefault(candidate => candidate.Reference == voice);
        return VoiceDisplay.ProviderVoiceName(voice, record);
    }
}
