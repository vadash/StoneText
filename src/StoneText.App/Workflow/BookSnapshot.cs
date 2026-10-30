using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// The fact that froze the book: a conversion checkpoint was written, a conversion run is in
/// flight, or an unfinished conversion is offered on disk. The snapshot names the fact once, so
/// the lock notice and every gate read the same predicate.
/// </summary>
internal enum BookLock
{
    Checkpointed,
    InFlight,
    Unfinished,
}

/// <summary>
/// The value a chapter row binds: the identity of the conversion that holds the chapter, the
/// one-based spine position, the source href, and whether the chapter is included. The conversion
/// identity and the spine position name the chapter; the href is display text, which a re-import
/// of the same book reuses. The snapshot publishes these values instead of the live chapter, so a
/// row can never act on a chapter the book no longer holds.
/// </summary>
internal sealed record ChapterInclusion(string ConversionId, int SpinePosition, string SourceHref, bool Included)
{
    /// <summary>
    /// Whether this value names the chapter at <paramref name="spinePosition"/> of the import with
    /// <paramref name="conversionId"/>. A re-import takes a fresh conversion identity, so a value
    /// from the replaced book names no chapter of the new one even when position and href match.
    /// </summary>
    internal bool Names(string conversionId, int spinePosition) =>
        ConversionId == conversionId && SpinePosition == spinePosition;
}

/// <summary>
/// One consistent read of everything the screens show about the live book: its import, its
/// analysis, the voice catalog, the cast with its readiness gate and accent selection, the
/// conversion status, whether the checkpoint froze the book, whether a conversion run is in
/// flight, and the unfinished conversion record the launch notice is projected from. Every reader
/// of the workflow takes one of these, so it can never pair a fact from one state of the book with
/// a fact from another — a conversion completes and clears the whole book on a background thread
/// while the screens read it.
/// </summary>
internal sealed record BookSnapshot(
    ImportResult? Import,
    AnalysisResult? Analysis,
    TtsCatalogResult? Catalog,
    CastSnapshot Cast,
    ConversionStatus Conversion,
    bool ConversionCheckpointed,
    bool ConversionInFlight,
    UnfinishedConversion? Unfinished,
    bool AnalysisAttempted,
    bool AnalysisInFlight)
{
    /// <summary>Whether a live import exists, so the book has chapters, a cast, and a preview area.</summary>
    public bool HasImport => Import is not null;

    /// <summary>
    /// The fact that froze the book, or null when the book is unlocked. A run in flight outranks
    /// the offer it is resuming, and the offer outranks a bare checkpoint because only it names
    /// the way out.
    /// </summary>
    public BookLock? Lock => LockOf(ConversionCheckpointed, ConversionInFlight, Unfinished);

    /// <summary>
    /// The lock precedence itself, shared with the freeze guard: a caller that has the three facts
    /// without a whole snapshot names the same lock the notice does.
    /// </summary>
    internal static BookLock? LockOf(bool checkpointed, bool inFlight, UnfinishedConversion? unfinished) =>
        inFlight
            ? BookLock.InFlight
            : unfinished is not null
                ? BookLock.Unfinished
                : checkpointed ? BookLock.Checkpointed : null;

    /// <summary>
    /// Whether the book is frozen: the snapshot names the fact that holds the lock, and this is
    /// that fact's presence. Progress and status stay readable while it is frozen.
    /// </summary>
    public bool IsBookLocked => Lock is not null;

    /// <summary>
    /// The visible notice for the fact that froze the book: empty when it is unlocked, and a
    /// failure for a lock kind that has no notice, so a new kind can never render empty text. The
    /// lock line and the conversion start gate read this one mapping.
    /// </summary>
    internal static string LockNoticeFor(BookLock? bookLock) => bookLock switch
    {
        BookLock.InFlight => "A conversion is running; the book and its cast are frozen.",
        BookLock.Unfinished => "An unfinished conversion exists. Resume it or discard its working data before starting another book; the book and its cast stay frozen.",
        BookLock.Checkpointed => "A conversion checkpoint was written; the book and its cast are frozen.",
        null => "",
        _ => throw new InvalidOperationException($"No lock notice is defined for {bookLock}."),
    };

    /// <summary>
    /// Whether the cast may still be edited: false once the checkpoint is written, because it froze
    /// the cast. An unfinished conversion alone does not freeze a cast the user has not started.
    /// </summary>
    public bool IsCastEditable => !ConversionCheckpointed && !ConversionInFlight;

    /// <summary>
    /// Every chapter of the live import in spine order, as the value its row binds; empty without an
    /// import. Each value names the conversion that published it, so a row cannot act on a chapter
    /// of a replaced book. A cleared book publishes an empty list, so a row read afterwards shows
    /// the cleared state instead of a chapter the book dropped.
    /// </summary>
    public IReadOnlyList<ChapterInclusion> Chapters =>
        Import is { } import
            ? import.Chapters
                .Select(chapter => new ChapterInclusion(
                    import.ConversionId, chapter.SpinePosition, chapter.SourceHref, chapter.Included))
                .ToArray()
            : [];

    /// <summary>
    /// The preview file for one generation of one voice, inside this import's owned work tree. The
    /// generation keeps concurrent preview runs from sharing one file. A snapshot without an import
    /// has no preview area to write into, so the call throws.
    /// </summary>
    public string PreviewFile(int generation, string voiceId, string container) =>
        (Import ?? throw new InvalidOperationException("Nothing to preview: import an EPUB first."))
            .Tree.PreviewFile(generation, voiceId, container);
}
