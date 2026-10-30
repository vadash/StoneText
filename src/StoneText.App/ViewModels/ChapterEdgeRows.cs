using StoneText.App.Workflow;

namespace StoneText.App.ViewModels;

/// <summary>
/// Presentation-only edge window: a book with more than ten chapter rows shows the first five and
/// last five rows, and a book with ten or fewer shows every row exactly once. It never changes
/// which chapters exist or their order.
/// </summary>
internal static class ChapterEdgeRows
{
    internal static IReadOnlyList<ChapterInclusion> Select(IReadOnlyList<ChapterInclusion> chapters) =>
        chapters.Count <= 10 ? chapters : chapters.Take(5).Concat(chapters.TakeLast(5)).ToArray();
}
