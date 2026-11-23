namespace StoneText.App.Analysis.Online;

/// <summary>One LLM-facing message: the role plus the exact text sent on the wire.</summary>
public sealed record OnlinePromptMessage(string Role, string Content);

/// <summary>One few-shot example: the model input plus the ideal JSON output.</summary>
public sealed record OnlinePromptExample(string Input, string Output, string? Label = null);

/// <summary>
/// One extract-stage character: the canonical name, every surface form, and the gender tag.
/// <see cref="ViewpointChapters"/> names the chapters where the character narrates as the
/// first-person "I". The merge and dedupe folds union it across absorbed duplicates.
/// <see cref="ExtractOutput"/> names the extract call that produced the entry; a negative
/// value means no output identity, and the link gate then treats the entry as its own output.
/// </summary>
public sealed record OnlineCharacter(string CanonicalName, IReadOnlyList<string> Variations, string Gender)
{
    public IReadOnlyList<int> ViewpointChapters { get; init; } = [];

    internal int ExtractOutput { get; init; } = -1;

    internal static IReadOnlyList<int> UnionViewpointChapters(
        IReadOnlyList<int> left,
        IReadOnlyList<int> right) => left.Concat(right).Distinct().Order().ToArray();
}
