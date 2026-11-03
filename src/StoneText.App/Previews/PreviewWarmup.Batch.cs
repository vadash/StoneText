using Serilog;

namespace StoneText.App.Previews;

/// <summary>
/// The bookkeeping a warm-up pass keeps for itself: the entries one pass covers, the outcome of one
/// item, and the failure claim that lets exactly one worker of a provider batch stop it.
/// </summary>
internal sealed partial class PreviewWarmup
{
    private static readonly ILogger Log = Serilog.Log.ForContext<PreviewWarmup>();

    /// <summary>One pass's work: the missing entries, in catalog order.</summary>
    private sealed record WarmupRequest(IReadOnlyList<PreviewVoice> Items);

    /// <summary>
    /// One item's outcome: a recording the pass committed, an entry the user's click already
    /// filled, a voice the provider rejected alone, or the failure message that stops the batch.
    /// </summary>
    private readonly record struct ItemOutcome(ItemOutcomeKind Kind, string? Message)
    {
        public static ItemOutcome Recorded { get; } = new(ItemOutcomeKind.Recorded, null);

        public static ItemOutcome AlreadyFilled { get; } = new(ItemOutcomeKind.AlreadyFilled, null);

        public static ItemOutcome Skipped { get; } = new(ItemOutcomeKind.Skipped, null);

        public static ItemOutcome Failed(string message) => new(ItemOutcomeKind.Failed, message);
    }

    private enum ItemOutcomeKind
    {
        Recorded,
        AlreadyFilled,
        Skipped,
        Failed,
    }

    /// <summary>One provider batch's failure claim, so exactly one worker stops and reports it.</summary>
    private sealed class Lane
    {
        private int _failed;

        public bool HasFailed => Volatile.Read(ref _failed) != 0;

        public bool Fail() => Interlocked.Exchange(ref _failed, 1) == 0;
    }
}
