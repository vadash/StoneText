using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>The stage a conversion failure belongs to: planning the text, freezing the checkpoint,
/// synthesizing speech, exporting chapter parts, finalizing the exported book, or removing the
/// conversion's owned work tree. Every failure names exactly one.</summary>
public enum ConversionStage
{
    Chunking,
    Checkpoint,
    Synthesis,
    Export,
    Finalize,

    /// <summary>Removing the conversion's owned temporary work tree after finalization.</summary>
    Cleanup,
}

/// <summary>The kind of line a failure shows. A typed conversion failure names its stage, an
/// unexpected stop names the operation whose exception escaped the workflow, and a typed discard
/// reports the cleanup message alone, because the offer stays and no stage has failed.</summary>
public enum ConversionFailureKind
{
    /// <summary>A typed conversion failure: the stage, the chunk or part, and the reason.</summary>
    Typed,

    /// <summary>A start attempt threw an exception the workflow did not type.</summary>
    StartStopped,

    /// <summary>A resume attempt threw an exception the workflow did not type.</summary>
    ResumeStopped,

    /// <summary>A discard threw an exception the workflow did not type.</summary>
    DiscardStopped,

    /// <summary>A discard threw its typed cleanup exception, whose message is the whole line.</summary>
    DiscardReported,
}

/// <summary>The lifecycle phase of a book conversion. The snapshot and recovery files are the
/// durable truth; this phase is the live view over it.</summary>
public enum ConversionPhase
{
    /// <summary>No conversion attempt has run for the current import.</summary>
    Idle,

    /// <summary>The checkpoint is frozen and chunks are being synthesized.</summary>
    Synthesizing,

    /// <summary>Synthesis finished and chapter parts are still being exported.</summary>
    Exporting,

    /// <summary>Every planned part committed and both metadata copies are being written.</summary>
    Finalizing,

    /// <summary>Every output and both metadata copies are committed, but cleanup is still pending,
    /// so the conversion is still unfinished.</summary>
    Finalized,

    /// <summary>Every output and both metadata copies are committed and the work tree is being
    /// removed.</summary>
    Cleaning,

    /// <summary>Finalization is complete and permanently recorded, but the work tree could not be
    /// removed; the conversion is still unfinished and still blocks a new book.</summary>
    CleanupPending,

    /// <summary>The work tree is gone; only the final audio and both metadata copies remain.</summary>
    Completed,

    /// <summary>The attempt failed visibly; the failure names its stage and chunk.</summary>
    Failed,

    /// <summary>The attempt was cancelled; committed chunks are kept.</summary>
    Cancelled,
}

/// <summary>
/// The durable finalization state of one conversion, as the recovery record holds it: no metadata
/// was attempted, an attempt is recorded but not both copies committed, or both copies are
/// committed. A finalized conversion is still unfinished, because cleanup has not run.
/// </summary>
public enum ConversionFinalizeState
{
    /// <summary>No finalization attempt was recorded; the metadata copies were never written.</summary>
    None,

    /// <summary>A finalization attempt is recorded but at least one copy is not committed yet.</summary>
    Pending,

    /// <summary>Both metadata copies are committed; only cleanup (#26) remains.</summary>
    Finalized,
}

/// <summary>One progress report of a conversion run; chunk and part counters are reported together
/// because export overlaps synthesis.</summary>
public sealed record ConversionProgress(
    string Stage, int CompletedChunks, int TotalChunks, int CompletedParts = 0, int TotalParts = 0);

/// <summary>One chapter part this conversion attempt exported: the chapter it belongs to, the
/// spine index, its zero-based part index inside the chapter, the chapter's part count, the
/// synthesis chunks it joined, and the file it wrote. A resumed run inherits parts an earlier
/// attempt exported, so those stay out of this list and never appear twice.</summary>
public sealed record ConversionPartFact(
    int ChapterOrdinal,
    int SpineIndex,
    int PartIndex,
    int PartCount,
    int ChunkCount,
    string FileName);

/// <summary>One visible conversion failure: the stage, the failing chunk when one is known, and
/// the user-visible reason.</summary>
public sealed record ConversionFailure(
    ConversionStage Stage,
    int? ChunkIndex,
    string? ChunkId,
    string? Role,
    string? Reason,
    int? ChapterSpineIndex = null,
    string? PartFileName = null)
{
    /// <summary>The stage as the label table names it, for use inside a sentence.</summary>
    public string StageLabel => ConversionProse.LabelFor(Stage);

    /// <summary>The stage as a sentence opens with it: its first letter capitalized.</summary>
    public string StageName => ConversionProse.Capitalize(StageLabel);

    /// <summary>Which kind of line this failure shows. Typed for every failure that carries a
    /// stage, and the operation name for an exception the workflow did not type.</summary>
    public ConversionFailureKind Kind { get; init; }
}

/// <summary>One role's switch to a fallback voice: which role and the fallback voice's id and provider.</summary>
public sealed record ConversionFallbackSwitch(string Role, string VoiceId, string Provider);

/// <summary>The current conversion state the UI renders: the phase, chunk progress, the
/// per-group request widths the run uses, the failure when the attempt failed, and the last
/// discard failure. The widths summarize the largest request width among each dispatch group's
/// participating providers, so the line names how the run spreads its requests across online,
/// CPU, and GPU work. The fallback share is the number of chunks a role's reserved fallback
/// voice actually voiced, plus the roles those chunks belong to, so the substitution a run made
/// stays visible after the work tree is gone. The record also carries the sentences the screen
/// shows for the stage and for a failure, so the words live with their facts and no reader
/// composes them.</summary>
public sealed record ConversionStatus(
    ConversionPhase Phase,
    ConversionStage? Stage,
    int CompletedChunks,
    int TotalChunks,
    int CompletedParts,
    int TotalParts,
    SynthesisGroupWidths Widths,
    ConversionFailure? Failure,
    int FallbackChunks,
    IReadOnlyList<string> FallbackRoles)
{
    /// <summary>Whether this attempt wrote its checkpoint. A cancelled or failed attempt that
    /// wrote none leaves the book editable, and its sentence says so.</summary>
    public bool CheckpointWritten { get; init; }

    /// <summary>
    /// The failure of the last discard attempt. A discard leaves the unfinished conversion
    /// offered and its phase unchanged, so this line is kept apart from <see cref="Failure"/>,
    /// which the failed phase's stage line names. Null once a discard succeeds or an attempt
    /// starts.
    /// </summary>
    public ConversionFailure? DiscardFailure { get; init; }

    /// <summary>
    /// The chunks whose best playable attempt was kept even though it still carried a quality
    /// defect. The stage line names them, so a defect the listener will hear stays visible
    /// after the work tree is gone; a chunk that regenerated clean names nothing.
    /// </summary>
    public IReadOnlyList<string> PopKeptChunks { get; init; } = [];

    /// <summary>
    /// The chunks whose every audited take failed synthesis verification, each labeled with its
    /// chapter and chunk id. The lowest-WER take was kept; the stage line and the Activity dock
    /// name them, so a garbled passage the listener will hear stays visible.
    /// </summary>
    public IReadOnlyList<string> AuditKeptChunks { get; init; } = [];

    /// <summary>
    /// Every role switch to a fallback voice this attempt made, in order, naming the role and the
    /// fallback voice. The Activity dock warns once per entry, so a substitution never stays
    /// silent and a later recovery is not mistaken for a switch never made.
    /// </summary>
    public IReadOnlyList<ConversionFallbackSwitch> FallbackSwitches { get; init; } = [];

    /// <summary>
    /// Every role whose assigned voice was restored by a successful cooldown probe, in order. The
    /// Activity dock notes each recovery once.
    /// </summary>
    public IReadOnlyList<string> FallbackRecoveries { get; init; } = [];

    /// <summary>
    /// The chapter parts this attempt exported, in export order. A resumed attempt inherits the
    /// parts an earlier one recorded, so the inherited parts are absent here.
    /// </summary>
    public IReadOnlyList<ConversionPartFact> CompletedPartFacts { get; init; } = [];

    /// <summary>
    /// The resolved final audiobook folder this attempt wrote, or null until the run finalizes
    /// and completes. The workflow resolves it through the same naming rule the export used, so
    /// no reader composes the folder name; a completed receipt shows this exact path.
    /// </summary>
    public string? OutputFolder { get; init; }

    /// <summary>
    /// The dock header while the run is live: the stage label and the committed counts. It is
    /// empty for a settled phase, so the header clears instead of restating a finished run. The
    /// counts name synthesis chunks and chapter parts separately because the two are not
    /// interchangeable.
    /// </summary>
    public string LiveText
    {
        get
        {
            if (Phase is not (ConversionPhase.Synthesizing
                or ConversionPhase.Exporting
                or ConversionPhase.Finalizing
                or ConversionPhase.Finalized
                or ConversionPhase.Cleaning))
                return "";
            return $"{LiveStageLabel} · {CompletedChunks} of {TotalChunks} chunks · "
                + $"{CompletedParts} of {TotalParts} chapter parts";
        }
    }

    /// <summary>
    /// The stage's short label for the dock's progress row, so a live row and the header never
    /// restate each other: the header owns the counts, the row owns the stage.
    /// </summary>
    public string LiveStageLabel => ConversionProse.Capitalize(ConversionProse.LabelFor(Stage));

    /// <summary>
    /// The line the screen shows for this status. A run that reached its fallback voices appends
    /// how many chunks they voiced and which roles, because the substitution changes what the
    /// listener hears; a run that kept a chunk's best playable attempt even though it still
    /// carried a defect names those chunks for the same reason. Each suffix is empty when its
    /// fact does not apply.
    /// </summary>
    public string StageText => CoreText + FallbackText + PopText + AuditText;

    /// <summary>
    /// The line the screen shows for a failed or stopped attempt, and the text the
    /// ConversionFailed event carries: empty when the record holds no failure. A discard failure
    /// takes precedence because it is the latest attempt. A typed failure names its stage, part
    /// or chunk, and reason; an unexpected stop names the operation whose exception escaped the
    /// workflow; a typed discard reports its cleanup message alone.
    /// </summary>
    public string FailureText => (DiscardFailure ?? Failure) switch
    {
        null => "",
        { Kind: ConversionFailureKind.StartStopped } failure => $"The conversion failed: {failure.Reason}",
        { Kind: ConversionFailureKind.ResumeStopped } failure => $"The resumed conversion failed: {failure.Reason}",
        { Kind: ConversionFailureKind.DiscardStopped } failure =>
            $"The unfinished conversion could not be discarded: {failure.Reason}",
        { Kind: ConversionFailureKind.DiscardReported } failure => failure.Reason ?? "",
        ConversionFailure failure => ConversionProse.FailureLineFor(failure),
    };

    private string CoreText => Phase switch
    {
        ConversionPhase.Idle => "",
        ConversionPhase.Finalizing => TotalParts == 0
            ? "Finalizing the book: writing both metadata copies."
            : $"Finalizing the book: {CompletedParts} of {TotalParts} chapter parts committed; "
                + "writing both metadata copies.",
        ConversionPhase.Finalized => TotalParts == 0
            ? "Book finalized: the book has no included speech, so no audio parts were produced. "
                + "Both metadata copies are committed; cleanup is still pending."
            : $"Book finalized: {CompletedParts} of {TotalParts} chapter parts and both metadata copies "
                + "committed. Cleanup is still pending.",
        ConversionPhase.Cleaning => "Cleaning up: removing the book's working data.",
        ConversionPhase.CleanupPending => "Cleanup pending: the book's final audio and both metadata copies are saved, but its working "
            + "data could not be removed. Resume cleanup or discard the working data before starting another book.",
        ConversionPhase.Completed => TotalParts == 0
            ? "Book complete: the book has no included speech, so no audio parts were produced; both metadata "
                + "copies are saved. The working data was removed; import an EPUB to start another book."
            : $"Book complete: {CompletedParts} of {TotalParts} chapter parts and both metadata "
                + "copies saved. The working data was removed; import an EPUB to start another book.",
        ConversionPhase.Exporting => $"Exporting chapter parts: {CompletedParts} of {TotalParts} parts committed.",
        ConversionPhase.Cancelled => CheckpointWritten
            ? $"Conversion cancelled: {CompletedChunks} of {TotalChunks} chunks committed; "
                + "the conversion is unfinished."
            : "Conversion cancelled before the checkpoint: nothing was written and the book stays editable.",
        ConversionPhase.Failed => FailedText,
        _ => SynthesisText,
    };

    private string FailedText
    {
        get
        {
            string stage = Failure?.StageName
                ?? ConversionProse.Capitalize(ConversionProse.LabelFor(Stage));
            string tail = CheckpointWritten
                ? "the conversion is unfinished."
                : "nothing was written and the book stays editable.";
            return $"{stage} failed: {CompletedChunks} of {TotalChunks} chunks committed; {tail}";
        }
    }

    private string SynthesisText
    {
        get
        {
            string label = ConversionProse.Capitalize(ConversionProse.LabelFor(Stage));
            if (TotalChunks == 0)
                return label + ".";
            string text = $"{label}: {CompletedChunks} of {TotalChunks} chunks committed.";
            if (Stage == ConversionStage.Synthesis)
                text += $" up to {Widths.Total} requests in parallel (online {Widths.Online}, CPU {Widths.Cpu}, GPU {Widths.Gpu}).";
            if (TotalParts > 0)
                text += $" {CompletedParts} of {TotalParts} chapter parts committed.";
            return text;
        }
    }

    private string FallbackText
    {
        get
        {
            if (FallbackChunks == 0)
                return "";
            string roles = string.Join(", ", FallbackRoles);
            return FallbackChunks == 1
                ? $" 1 chunk was voiced by its role's fallback voice ({roles})."
                : $" {FallbackChunks} chunks were voiced by their roles' fallback voices ({roles}).";
        }
    }

    private string AuditText
    {
        get
        {
            if (AuditKeptChunks.Count == 0)
                return "";
            string chunks = string.Join(", ", AuditKeptChunks);
            return AuditKeptChunks.Count == 1
                ? $" 1 chunk kept its lowest-WER take after synthesis verification failed ({chunks})."
                : $" {AuditKeptChunks.Count} chunks kept their lowest-WER take after synthesis verification failed ({chunks}).";
        }
    }

    private string PopText
    {
        get
        {
            if (PopKeptChunks.Count == 0)
                return "";
            string chunks = string.Join(", ", PopKeptChunks);
            return PopKeptChunks.Count == 1
                ? $" 1 chunk kept its best playable attempt, which still carried a defect ({chunks})."
                : $" {PopKeptChunks.Count} chunks kept their best playable attempt, which still carried a defect ({chunks}).";
        }
    }
}

/// <summary>The one mapping from a stage to the words the screen uses for it.</summary>
file static class ConversionProse
{
    public static string LabelFor(ConversionStage? stage) => stage switch
    {
        ConversionStage.Chunking => "chunking text",
        ConversionStage.Checkpoint => "writing the conversion checkpoint",
        ConversionStage.Export => "exporting chapter parts",
        ConversionStage.Finalize => "finalizing the book",
        ConversionStage.Cleanup => "cleanup",
        _ => "synthesizing speech",
    };

    public static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>
    /// The line a typed failure shows: its stage, the part file or chunk id when one is known,
    /// the chapter, index, and role in parentheses beside it, and the reason. A failure with no
    /// reason still names why the screen cannot be more specific.
    /// </summary>
    public static string FailureLineFor(ConversionFailure failure)
    {
        string stage = failure.StageName;
        var details = new List<string>();
        if (failure.PartFileName is not null)
            details.Add(failure.PartFileName);
        else if (failure.ChunkId is not null)
            details.Add(failure.ChunkId);
        var inside = new List<string>();
        if (failure.ChapterSpineIndex is not null)
            inside.Add($"chapter {failure.ChapterSpineIndex}");
        if (failure.ChunkIndex is not null)
            inside.Add($"index {failure.ChunkIndex}");
        if (failure.Role is not null)
            inside.Add($"role {failure.Role}");
        if (details.Count > 0 && inside.Count > 0)
            details.Add("(" + string.Join(", ", inside) + ")");
        else if (details.Count == 0)
            details.AddRange(inside);
        string reason = failure.Reason ?? "the conversion stopped without a reason";
        return details.Count > 0
            ? $"{stage} failed — {string.Join(" ", details)}: {reason}"
            : $"{stage} failed — {reason}";
    }
}

/// <summary>A typed visible conversion failure at the workflow seam. The reason names what went
/// wrong without exposing package text, and the stage plus chunk identify where it happened.</summary>
public sealed class ConversionFailedException : Exception
{
    public ConversionFailedException(
        ConversionStage stage,
        string reason,
        int? chunkIndex = null,
        string? chunkId = null,
        string? role = null,
        TtsFailureCategory? category = null,
        bool isMismatch = false,
        int? chapterSpineIndex = null,
        string? partFileName = null)
        : base(reason)
    {
        Stage = stage;
        ChunkIndex = chunkIndex;
        ChunkId = chunkId;
        Role = role;
        Category = category;
        IsMismatch = isMismatch;
        ChapterSpineIndex = chapterSpineIndex;
        PartFileName = partFileName;
    }

    public ConversionStage Stage { get; }

    public int? ChunkIndex { get; }

    public string? ChunkId { get; }

    public string? Role { get; }

    public string? Reason => Message;

    public TtsFailureCategory? Category { get; }

    /// <summary>True when the run stopped because the synthesis profile changed mid-conversion.</summary>
    public bool IsMismatch { get; }

    /// <summary>The source chapter of a failed export part, when one is known.</summary>
    public int? ChapterSpineIndex { get; }

    /// <summary>The planned file name of a failed export part, when one is known.</summary>
    public string? PartFileName { get; }
}

/// <summary>
/// A cleanup or discard of a conversion's owned work tree that could not complete. The work tree
/// is still present, so the unfinished conversion remains offered and still blocks another book.
/// </summary>
public sealed class ConversionCleanupException : Exception
{
    public ConversionCleanupException(string message)
        : base(message)
    {
    }

    public ConversionCleanupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
