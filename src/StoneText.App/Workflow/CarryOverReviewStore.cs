using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Workspace;

namespace StoneText.App.Workflow;

/// <summary>The minimal same-conversion carry-over checkpoint.</summary>
internal sealed record CarryOverReviewDocument(
    string SourcePath,
    IReadOnlyList<CarryOverCandidate> Candidates,
    int MinorHiddenCount,
    bool Pending);

internal static class CarryOverReviewStore
{
    internal static void Save(ConversionWorkTree tree, CarryOverReview review)
    {
        var document = new CarryOverReviewDocument(
            review.SourcePath,
            review.Candidates,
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
                return null;
            return new CarryOverReview(
                document.SourcePath,
                document.Candidates,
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

    internal static void Delete(ConversionWorkTree tree) =>
        AtomicFile.DeleteQuietly(tree.At("carry-over.json"));
}
