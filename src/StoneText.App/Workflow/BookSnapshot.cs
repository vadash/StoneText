using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.Speech;

namespace StoneText.App.Workflow;

/// <summary>
/// One consistent read of everything the screens show about the live book: its import, its
/// analysis, the voice catalog, the cast with its readiness gate and accent selection, the
/// conversion status, whether the checkpoint froze the book, whether a conversion run is in
/// flight, and the unfinished conversion offered on disk. Every reader of the workflow takes one
/// of these, so it can never pair a fact from one state of the book with a fact from another —
/// a conversion completes and clears the whole book on a background thread while the screens
/// read it.
/// </summary>
internal sealed record BookSnapshot(
    ImportResult? Import,
    AnalysisResult? Analysis,
    TtsCatalogResult? Catalog,
    CastSnapshot Cast,
    ConversionStatus Conversion,
    bool ConversionCheckpointed,
    bool ConversionInFlight,
    ConversionRecoveryOffer? Unfinished,
    bool AnalysisAttempted,
    bool AnalysisInFlight)
{
    /// <summary>Whether a live import exists, so the book has chapters, a cast, and a preview area.</summary>
    public bool HasImport => Import is not null;

    /// <summary>
    /// Whether the book is frozen: a conversion exists or is starting, or an unfinished conversion
    /// on disk blocks another one. Progress and status stay readable while it is frozen.
    /// </summary>
    public bool IsBookLocked => ConversionCheckpointed || ConversionInFlight || Unfinished is not null;

    /// <summary>
    /// Whether the cast may still be edited: false once the checkpoint is written, because it froze
    /// the cast. An unfinished conversion alone does not freeze a cast the user has not started.
    /// </summary>
    public bool IsCastEditable => !ConversionCheckpointed && !ConversionInFlight;

    /// <summary>The included chapters in spine order, with their exact text; empty without an import.</summary>
    public IReadOnlyList<Chapter> IncludedChapters =>
        Import?.Chapters.Where(chapter => chapter.Included).ToArray() ?? [];

    /// <summary>
    /// The preview file for one generation of one voice, inside this import's owned work tree. The
    /// generation keeps concurrent preview runs from sharing one file. A snapshot without an import
    /// has no preview area to write into, so the call throws.
    /// </summary>
    public string PreviewFile(int generation, string voiceId, string container) =>
        (Import ?? throw new InvalidOperationException("Nothing to preview: import an EPUB first."))
            .Tree.PreviewFile(generation, voiceId, container);
}
