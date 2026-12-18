using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>The minimal same-conversion carry-over checkpoint.</summary>
internal sealed record CarryOverReviewDocument(
    string SourcePath,
    IReadOnlyList<CarryOverStoredCandidate> Candidates,
    int MinorHiddenCount,
    bool Pending);

internal static class CarryOverReviewStore
{
    internal static void Save(ConversionWorkTree tree, CarryOverReview review)
    {
        var document = new CarryOverReviewDocument(
            review.SourcePath,
            review.Candidates.Select(Store).ToArray(),
            review.MinorHiddenCount,
            review.Pending);
        AtomicFile.WriteAllBytesAtomic(
            tree.At("carry-over.json"),
            ConversionJson.SerializeToUtf8(document),
            overwrite: true);
    }

    internal static CarryOverReview? Load(ConversionWorkTree tree)
    {
        string path = tree.At("carry-over.json");
        if (!File.Exists(path))
            return null;
        try
        {
            using FileStream stream = File.OpenRead(path);
            CarryOverReviewDocument? document = JsonSerializer.Deserialize<CarryOverReviewDocument>(stream, ConversionJson.Options);
            if (document?.SourcePath is null || document.Candidates is null)
            {
                return null;
            }
            return new CarryOverReview(
                document.SourcePath,
                document.Candidates.Select(Restore).ToArray(),
                document.MinorHiddenCount)
            {
                Pending = document.Pending,
            };
        }
        catch (Exception failure) when (failure is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Removes the stored review; a missing file is a no-op, while an IO failure propagates so the caller can log it.</summary>
    internal static void Delete(ConversionWorkTree tree) => File.Delete(tree.At("carry-over.json"));

    private static CarryOverStoredCandidate Store(CarryOverCandidate candidate) =>
        new(
            candidate.CharacterId,
            candidate.SourceCharacterId,
            candidate.DisplayName,
            candidate.SourceDisplayName,
            candidate.PassageCount,
            candidate.SourcePassageCount,
            candidate.SharedPassages,
            candidate.DestinationRank,
            candidate.SourceRank,
            candidate.MatchBand,
            candidate.Ambiguous,
            candidate.Contaminated,
            candidate.Eligible,
            candidate.Voice,
            candidate.Provenance,
            candidate.ConflictReason,
            candidate.ImportantUnmatched,
            candidate.Selected,
            candidate.Applied,
            candidate.Stale,
            candidate.PreviousAssignment,
            candidate.Dropped,
            candidate.Replaced,
            candidate.SemanticPromoted,
            candidate.SemanticEvidence);

    private static CarryOverCandidate Restore(CarryOverStoredCandidate candidate) =>
        new(
            candidate.CharacterId,
            candidate.SourceCharacterId,
            candidate.DisplayName,
            candidate.SourceDisplayName,
            candidate.PassageCount,
            candidate.SourcePassageCount,
            candidate.SharedPassages,
            candidate.DestinationRank,
            candidate.SourceRank,
            candidate.MatchBand,
            candidate.Ambiguous,
            candidate.Contaminated,
            candidate.Eligible,
            candidate.Voice,
            candidate.Provenance,
            candidate.ConflictReason,
            candidate.ImportantUnmatched,
            candidate.Selected,
            candidate.Applied,
            candidate.Stale,
            candidate.PreviousAssignment,
            candidate.Dropped,
            candidate.Replaced,
            SemanticEvidence: candidate.SemanticEvidence,
            SemanticPromoted: candidate.SemanticPromoted);

}
internal sealed record CarryOverStoredCandidate(
    string CharacterId,
    string SourceCharacterId,
    string DisplayName,
    string SourceDisplayName,
    int PassageCount,
    int SourcePassageCount,
    int SharedPassages,
    int DestinationRank,
    int SourceRank,
    CarryOverBand MatchBand,
    bool Ambiguous,
    bool Contaminated,
    bool Eligible,
    VoiceReference? Voice,
    VoiceProvenance? Provenance,
    string? ConflictReason,
    bool ImportantUnmatched,
    bool Selected,
    bool Applied,
    bool Stale,
    CastAssignment? PreviousAssignment,
    bool Dropped,
    bool Replaced,
    bool SemanticPromoted = false,
    string? SemanticEvidence = null);
