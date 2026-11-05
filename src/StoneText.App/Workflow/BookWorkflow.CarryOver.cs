namespace StoneText.App.Workflow;

/// <summary>
/// The carry-over source the Book screen attaches to the live book. A source belongs to the import
/// it was picked for and to an unanalyzed book, so a read that settles after a new import or after
/// an analysis finished is dropped silently instead of landing on a book it does not describe.
/// </summary>
public sealed partial class BookWorkflow
{
    /// <summary>
    /// Attaches the picked source to the book it was read for. The write lands only while the
    /// book still holds that conversion and has no analysis; otherwise it is a no-op, which is the
    /// stale read after a new import or the read that outlived its own analysis.
    /// </summary>
    internal void AttachCarryOver(string conversionId, CarryOverSource source) =>
        _state.Update(facts =>
        {
            if (facts.Import?.ConversionId == conversionId && facts.Analysis is null)
                facts.CarryOver = source;
        });
}
