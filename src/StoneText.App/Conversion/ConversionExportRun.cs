using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The audio-export phase of one frozen conversion. It overlaps synthesis: a chapter is queued
/// only when every chunk it needs is committed and valid, so a finished chapter exports while
/// other chapters still synthesize. Output order comes from the frozen part plan, never from
/// completion order. At most the configured number of FFmpeg jobs runs at once — one job is one
/// output part and one process — and no chapter is launched before it is ready. Each part is
/// encoded to a sibling temporary file, probed and hashed, moved into place, and only then
/// recorded; a failure stops new export work with a visible reason naming the chapter and part.
/// </summary>
internal sealed partial class ConversionExportRun
{
    private readonly ConversionSnapshot _snapshot;
    private readonly PartPlan _plan;
    private readonly ConversionWorkTree _tree;
    private readonly string _booksParent;
    private readonly string _bookDirectory;
    private readonly string _bookFolderName;
    private readonly IOpusPartEncoder _encoder;
    private readonly int _concurrency;
    private readonly int _validationParallelism;
    private readonly ConversionRecoveryLedger _recovery;
    private readonly CancellationTokenSource _conversionCancellation;
    private readonly CancellationToken _cancellation;
    private readonly Action<int, PlannedPart?>? _partCommitted;

    private readonly object _lock = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Dictionary<int, PlannedChapter> _chaptersBySpine = [];
    private readonly Dictionary<int, HashSet<int>> _chapterChunkIndices = [];
    private readonly Dictionary<int, int> _chapterCommitted = [];
    private readonly Dictionary<int, List<PlannedPart>> _remainingByChapter = [];
    private readonly Queue<PlannedChapter> _ready = new();
    private readonly HashSet<int> _queuedSpines = [];
    private readonly Dictionary<int, CommittedChunk> _committed = [];
    private readonly Dictionary<string, PlannedPart> _partsByName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _completedParts = new(StringComparer.Ordinal);
    private bool _synthesisSettled;
    private bool _started;
    private int _completedPartCount;
    private ConversionFailedException? _failure;

    private bool _directoryEnsured;

    public ConversionExportRun(
        ConversionSnapshot snapshot,
        PartPlan plan,
        ConversionWorkTree tree,
        string booksParent,
        IOpusPartEncoder encoder,
        int concurrency,
        ConversionRecoveryLedger recovery,
        CancellationTokenSource conversionCancellation,
        int validationParallelism,
        Action<int, PlannedPart?>? partCommitted = null)
    {
        _snapshot = snapshot;
        _plan = plan;
        _tree = tree;
        _booksParent = booksParent;
        _bookFolderName = BookOutput.FolderName(snapshot.Book.BookStem, snapshot.ConversionId);
        _bookDirectory = Path.Combine(booksParent, _bookFolderName);
        _encoder = encoder;
        _concurrency = Math.Max(1, concurrency);
        _validationParallelism = Math.Max(1, validationParallelism);
        _recovery = recovery;
        _conversionCancellation = conversionCancellation;
        _cancellation = conversionCancellation.Token;
        _partCommitted = partCommitted;

        foreach (PlannedChapter chapter in plan.Chapters)
        {
            _chaptersBySpine[chapter.SpineIndex] = chapter;
            _chapterChunkIndices[chapter.SpineIndex] = [.. chapter.Chunks.Select(chunk => chunk.Index)];
            _chapterCommitted[chapter.SpineIndex] = 0;
            _remainingByChapter[chapter.SpineIndex] = [.. chapter.Parts];
        }
        foreach (PlannedPart part in plan.Parts)
            _partsByName[part.FileName] = part;
        _completedPartCount = 0;
    }

    public ConversionFailedException? Failure => _failure;

    public int CompletedParts => Volatile.Read(ref _completedPartCount);

    public int TotalParts => _plan.TotalParts;

    public string BookDirectory => _bookDirectory;
}
