using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// Shared fixtures for the conversion tests: pinned-format MP3 byte builders, a scripted speech
/// provider, a progress collector, and the canned analysis used to reach a ready cast without a
/// worker process.
/// </summary>
internal static class ConversionTestSupport
{
    /// <summary>Bytes per MPEG-2 Layer III 24 kHz mono 96 kbps frame: 72 * 96000 / 24000.</summary>
    public const int NativeFrameBytes = 288;

    /// <summary>Seconds per native frame: 576 samples at 24 kHz.</summary>
    public const double NativeFrameSeconds = 576 / 24000.0;

    public const int NativeSampleRateHz = 24000;

    public const int NativeBitrateBps = 96000;

    /// <summary>The pinned native header: MPEG-2, Layer III, no CRC, 96 kbps, 24 kHz, mono.</summary>
    private static ReadOnlySpan<byte> NativeHeader => [0xFF, 0xF3, 0xA4, 0xC0];

    public static byte[] NativeFrames(int frames)
    {
        byte[] audio = new byte[frames * NativeFrameBytes];
        for (int index = 0; index < frames; index++)
            NativeHeader.CopyTo(audio.AsSpan(index * NativeFrameBytes));
        return audio;
    }

    /// <summary>Complete frames followed by a truncated trailing frame: a partial download shape.</summary>
    public static byte[] PartialFrames(int frames)
    {
        byte[] audio = NativeFrames(frames);
        var trailing = new byte[12];
        NativeHeader.CopyTo(trailing);
        return [.. audio, .. trailing];
    }

    /// <summary>MPEG-2 Layer III 24 kHz 96 kbps with stereo mode bits: the wrong channel layout.</summary>
    public static byte[] StereoFrames(int frames)
    {
        byte[] audio = NativeFrames(frames);
        for (int index = 0; index < frames; index++)
            audio[(index * NativeFrameBytes) + 3] = 0x00;
        return audio;
    }

    /// <summary>MPEG-1 Layer III 44.1 kHz mono 96 kbps frames: the wrong sample rate and version.</summary>
    public static byte[] Mpeg1Frames(int frames)
    {
        const int frameBytes = 313;
        byte[] audio = new byte[frames * frameBytes];
        for (int index = 0; index < frames; index++)
        {
            audio[index * frameBytes] = 0xFF;
            audio[(index * frameBytes) + 1] = 0xFB;
            audio[(index * frameBytes) + 2] = 0x70;
            audio[(index * frameBytes) + 3] = 0xC0;
        }
        return audio;
    }

    public static int ScalarCount(string text) => UnicodeText.ScalarCount(text);

    public static AnalysisResult AnalysisFor(string characters, string unknownSpans = "[]") =>
        AnalysisResult.FromJson($$"""{"characters":{{characters}},"unknown_spans":{{unknownSpans}}}""", "inline");

    /// <summary>A JSON array of character rows, each built by <see cref="Character"/>.</summary>
    public static string Characters(params string[] rows) => "[" + string.Join(",", rows) + "]";

    public static string Character(
        string id, string spansJson, string displayName = "Name", int passageCount = 1, string aliasesJson = "[]") =>
        $$"""
        {"character_id":"{{id}}","display_name":"{{displayName}}","passage_count":{{passageCount}},"aliases":{{aliasesJson}},"spans":{{spansJson}}}
        """;

    public static string Span(int spineIndex, int charStart, int charEnd) =>
        $$"""
        {"spine_index":{{spineIndex}},"source_href":"h","char_start":{{charStart}},"char_end":{{charEnd}}}
        """;

    /// <summary>An Edge catalog holding the named voices, all built-in and available.</summary>
    public static EdgeCatalogResult CatalogFor(params string[] voiceIds) => new(
        voiceIds.Select(voiceId => new VoiceCatalogRecord(
            new VoiceReference(EdgeProvider.ProviderId, voiceId),
            BuiltIn: true,
            voiceId,
            Description: null,
            VoiceGender.Unknown,
            VoiceAccent.Us,
            SourceRevision: "fixture-catalog-1",
            Available: true,
            ProblemReason: null)).ToArray(),
        SourceRevision: "fixture-catalog-1",
        RetrievedAt: DateTimeOffset.UnixEpoch);

    public static string Sha256Of(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Sha256OfFile(string path) => Sha256Of(File.ReadAllBytes(path));

    /// <summary>A work-tree JSON document, parsed whole so a test can edit one field and write it back.</summary>
    public static JsonNode ReadNode(string path) => JsonNode.Parse(File.ReadAllBytes(path))!;

    public static void WriteJson(string path, JsonNode node) =>
        File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>The exported part file names in this conversion's book folder, in name order.</summary>
    public static string[] PartFiles(ReadyWorkflow ready)
    {
        string folder = Path.Combine(
            ready.DataRoot, "books", BookOutput.FolderName("ready", ReadyWorkflow.ConversionId));
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.opus")
                .Select(path => Path.GetFileName(path)!)
                .Order(StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    /// <summary>The part entries of the recovery record, or an empty list when it names none.</summary>
    public static RecoveryPart[] RecordedParts(ReadyWorkflow ready) => RecordedPartsFrom(ready.WorkRoot);

    /// <summary>
    /// The part entries of the recovery record at a work root, or an empty list when it names none.
    /// A run that cleaned up has no record left, so a test reads this from a captured copy of the
    /// tree taken at the <c>"finalized"</c> report.
    /// </summary>
    public static RecoveryPart[] RecordedPartsFrom(string workRoot)
    {
        string recoveryPath = Path.Combine(workRoot, "recovery.json");
        if (!File.Exists(recoveryPath))
            return [];
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(recoveryPath));
        if (document.RootElement.TryGetProperty("parts", out JsonElement parts)
            && parts.ValueKind == JsonValueKind.Array)
        {
            return parts.Deserialize<RecoveryPart[]>(ConversionJson.Options) ?? [];
        }
        return [];
    }

    /// <summary>The finished book folder: <c>&lt;DATA&gt;/books/&lt;stem&gt;--&lt;id&gt;</c>.</summary>
    public static string BookFolder(ReadyWorkflow ready) =>
        Path.Combine(ready.DataRoot, "books", BookOutput.FolderName("ready", ReadyWorkflow.ConversionId));

    /// <summary>The two exported metadata copies of the finished book, read as raw bytes.</summary>
    public static (byte[] Audio, byte[] Parent) MetadataCopies(ReadyWorkflow ready)
    {
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        return (
            File.ReadAllBytes(BookOutput.AudioMetadataPath(booksParent, folder)),
            File.ReadAllBytes(BookOutput.ParentMetadataPath(booksParent, folder)));
    }

    /// <summary>
    /// The parts the exported metadata records, read from the surviving copy beside the audio. It
    /// is the durable part identity once cleanup has removed the work tree and its recovery record.
    /// </summary>
    public static ExportedPart[] ExportedParts(ReadyWorkflow ready)
    {
        string booksParent = Path.Combine(ready.DataRoot, "books");
        string folder = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(BookOutput.AudioMetadataPath(booksParent, folder)));
        return document.RootElement.GetProperty("parts").Deserialize<ExportedPart[]>(ConversionJson.Options)
            ?? [];
    }

    /// <summary>Every completed part's hash and write time, keyed by file name, in name order.</summary>
    public static Dictionary<string, (string Hash, DateTime Written)> PartState(string bookFolder) =>
        Directory.GetFiles(bookFolder, "*.opus")
            .Order(StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetFileName(path)!,
                path => (Sha256OfFile(path), File.GetLastWriteTimeUtc(path)));

    /// <summary>Asserts every recorded part is still present with its original bytes and write time.</summary>
    public static void AssertPartsUnchanged(
        Dictionary<string, (string Hash, DateTime Written)> before, string bookFolder)
    {
        foreach ((string name, (string hash, DateTime written)) in before)
        {
            string path = Path.Combine(bookFolder, name);
            Assert.True(File.Exists(path), path);
            Assert.Equal(hash, Sha256OfFile(path));
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        }
    }
}

/// <summary>
/// Forwards every report to each inner progress in order, so one run can feed a collector and a
/// work-tree capture at the same time.
/// </summary>
internal sealed class TeeProgress(params IProgress<ConversionProgress>[] targets) : IProgress<ConversionProgress>
{
    public void Report(ConversionProgress value)
    {
        foreach (IProgress<ConversionProgress> target in targets)
            target.Report(value);
    }
}

/// <summary>
/// An <see cref="IProgress{T}"/> that runs its callback synchronously on the reporting thread.
/// Workflow progress reporting is synchronous, so a test can observe the durable work tree at the
/// exact moment a stage is reported — for example copying the tree aside at <c>"finalized"</c>
/// before the cleanup removes it.
/// </summary>
internal sealed class InlineProgress(Action<ConversionProgress> onReport) : IProgress<ConversionProgress>
{
    public void Report(ConversionProgress value) => onReport(value);
}

/// <summary>
/// A copy of one conversion's work tree, taken at a chosen progress report — the
/// <c>"finalized"</c> report is the last moment the tree exists — so a test can assert the durable
/// facts the run proved and can put the pre-cleanup tree back when it needs a real unfinished pair.
/// The copy lives under the test's own directory and is removed with it.
/// </summary>
internal sealed class WorkTreeCapture : IDisposable
{
    private bool _captured;

    public WorkTreeCapture(string source, string copyRoot)
    {
        Source = source;
        CopyRoot = copyRoot;
    }

    public string Source { get; }

    /// <summary>The captured copy's root; paths inside it mirror the work tree's own.</summary>
    public string CopyRoot { get; }

    public bool Captured => _captured;

    /// <summary>Progress that copies the work tree aside the first time the run reports finalized.</summary>
    public IProgress<ConversionProgress> AtFinalized => At("finalized");

    /// <summary>Progress that copies the work tree aside at the given stage report.</summary>
    public IProgress<ConversionProgress> At(string stage) => new InlineProgress(report =>
    {
        if (report.Stage == stage)
            Capture();
    });

    /// <summary>Copies the work tree aside once; later reports change nothing.</summary>
    public void Capture()
    {
        if (_captured)
            return;
        CopyDirectory(Source, CopyRoot);
        _captured = true;
    }

    /// <summary>Copies the captured tree back into a work root so discovery offers it again.</summary>
    public void Restore(string workRoot)
    {
        Assert.True(_captured, "The work tree was never captured.");
        if (Directory.Exists(workRoot))
            Directory.Delete(workRoot, recursive: true);
        CopyDirectory(CopyRoot, workRoot);
    }

    /// <summary>Removes the captured copy; a case directory is disposable test scratch.</summary>
    public void Dispose()
    {
        if (Directory.Exists(CopyRoot))
            Directory.Delete(CopyRoot, recursive: true);
    }

    /// <summary>A path inside the captured copy, given the work-tree-relative segments.</summary>
    public string PathOf(params string[] relativeSegments) =>
        Path.Combine([CopyRoot, .. relativeSegments]);

    /// <summary>Copies every file of one tree into another, creating the folders it needs.</summary>
    public static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}

/// <summary>
/// A finalized conversion retained on disk. Finalization is only observable inside the run now
/// that cleanup follows it, so this fixture copies the work tree aside at the <c>"finalized"</c>
/// report of a real run and restores it, leaving a valid finalized pair under the work parent.
/// A marker-only variant then removes the snapshot and the disposable areas, which is exactly the
/// state a crash that deleted them first leaves behind.
/// </summary>
internal static class FinalizedConversion
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    public static Task<WorkTreeCapture> RetainAsync(ReadyWorkflow ready, bool markerOnly = false) =>
        RetainAsync(ready, markerOnly, atFinalized: null);

    /// <summary>
    /// Runs the ready book to completion while keeping its finalized tree, then restores that tree
    /// so the same data root again offers a finalized conversion. <paramref name="atFinalized"/>
    /// runs synchronously at the report, which is the only moment the retained tree and the
    /// committed outputs can be read together.
    /// </summary>
    public static async Task<WorkTreeCapture> RetainAsync(
        ReadyWorkflow ready, bool markerOnly, Action? atFinalized)
    {
        var capture = new WorkTreeCapture(
            ready.WorkRoot, Path.Combine(Path.GetDirectoryName(ready.DataRoot)!, "captured-finalized"));
        var observer = new InlineProgress(report =>
        {
            if (report.Stage == "finalized")
                atFinalized?.Invoke();
        });
        await ready.Workflow.StartConversionAsync(
            CancellationToken.None,
            new ProgressChain(capture.AtFinalized, observer)).WaitAsync(Wait);
        Assert.True(capture.Captured, "The run never reported finalized.");
        capture.Restore(ready.WorkRoot);
        if (!markerOnly)
            return capture;

        File.Delete(Path.Combine(ready.WorkRoot, "snapshot.json"));
        foreach (string area in new[] { "analysis", "preview" })
        {
            string path = Path.Combine(ready.WorkRoot, area);
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        return capture;
    }

    /// <summary>Forwards one report to two progresses, in order.</summary>
    private sealed class ProgressChain(IProgress<ConversionProgress> first, IProgress<ConversionProgress> second)
        : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value)
        {
            first.Report(value);
            second.Report(value);
        }
    }
}

/// <summary>A provider whose catalog fails and which records any synthesis request it receives.</summary>
internal sealed class FailingCatalogProvider : IEdgeSpeechProvider
{
    public List<EdgeSynthesisRequest> Requests { get; } = [];

    public EdgeCatalogResult Catalog(CancellationToken cancellation) =>
        throw new EdgeFailedException("The voice catalog is unavailable.", EdgeFailureKind.WorkerReported);

    public EdgeSynthesisResult Synthesize(
        EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
    {
        Requests.Add(request);
        throw new InvalidOperationException("No synthesis request may run after a catalog failure.");
    }
}

/// <summary>
/// A speech provider bound by the conversion tests: a canned catalog plus a scripted
/// <see cref="Synthesize"/> body that writes the bytes the test decides.
/// </summary>
internal sealed class ScriptedProvider(
    EdgeCatalogResult catalog,
    Func<EdgeSynthesisRequest, EdgeSynthesisSettings, CancellationToken, EdgeSynthesisResult> synthesize) : IEdgeSpeechProvider
{
    private readonly List<EdgeSynthesisRequest> _requests = [];

    private int _catalogCalls;
    private int _inFlight;
    private int _maxInFlight;

    public IReadOnlyList<EdgeSynthesisRequest> Requests
    {
        get
        {
            lock (_requests)
                return _requests.ToArray();
        }
    }

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    /// <summary>How often the catalog was read; an offline resume proves this stays zero.</summary>
    public int CatalogCalls => Volatile.Read(ref _catalogCalls);

    public EdgeCatalogResult Catalog(CancellationToken cancellation)
    {
        Interlocked.Increment(ref _catalogCalls);
        return catalog;
    }

    public EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
    {
        lock (_requests)
            _requests.Add(request);
        int inFlight = Interlocked.Increment(ref _inFlight);
        int maxInFlight = Volatile.Read(ref _maxInFlight);
        while (inFlight > maxInFlight)
        {
            int observed = Interlocked.CompareExchange(ref _maxInFlight, inFlight, maxInFlight);
            if (observed == maxInFlight)
                break;
            maxInFlight = observed;
        }

        try
        {
            return synthesize(request, settings, cancellation);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    public static EdgeSynthesisResult Result(EdgeSynthesisRequest request, int frames) => new(
        request.Voice,
        request.DestinationPath,
        EdgeProvider.OutputContainer,
        ConversionTestSupport.NativeSampleRateHz,
        EdgeProvider.OutputChannels,
        ConversionTestSupport.NativeBitrateBps,
        frames * ConversionTestSupport.NativeFrameSeconds);

    /// <summary>Writes the given bytes and reports the declared duration the caller names.</summary>
    public static Func<EdgeSynthesisRequest, EdgeSynthesisSettings, CancellationToken, EdgeSynthesisResult> Writing(
        byte[] audio, int declaredFrames)
    {
        return (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, audio);
            return Result(request, declaredFrames);
        };
    }
}

/// <summary>
/// The scripted export encoder for fast seam tests. It writes a self-describing fake part whose
/// bytes carry the measured member duration, so a later Inspect (even from another encoder
/// instance) validates the same facts the real bundled encoder would. It records every request
/// and its maximum in-flight count, and never spawns a process.
/// </summary>
internal sealed class ScriptedOpusEncoder : IOpusPartEncoder
{
    private const string Magic = "OPUSFAKE\n";

    private readonly object _lock = new();
    private readonly List<PartEncodingRequest> _requests = [];
    private int _inFlight;
    private int _maxInFlight;
    private long _lastSize;

    public Func<PartEncodingRequest, CancellationToken, EncodedPart>? Handler { get; set; }

    public Func<string, CancellationToken, EncodedPart>? InspectHandler { get; set; }

    public IReadOnlyList<PartEncodingRequest> Requests
    {
        get
        {
            lock (_lock)
                return _requests.ToArray();
        }
    }

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    public long LastSize => Interlocked.Read(ref _lastSize);

    public EncodedPart Encode(PartEncodingRequest request, CancellationToken cancellation)
    {
        lock (_lock)
            _requests.Add(request);
        int inFlight = Interlocked.Increment(ref _inFlight);
        int observed = Volatile.Read(ref _maxInFlight);
        while (inFlight > observed)
        {
            int previous = Interlocked.CompareExchange(ref _maxInFlight, inFlight, observed);
            if (previous == observed)
                break;
            observed = previous;
        }
        try
        {
            cancellation.ThrowIfCancellationRequested();
            return (Handler ?? DefaultEncode)(request, cancellation);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    public EncodedPart Inspect(string path, string expectedTitle, int expectedTrack, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return InspectHandler?.Invoke(path, cancellation) ?? DefaultInspect(path);
    }

    public void Dispose()
    {
    }

    private EncodedPart DefaultEncode(PartEncodingRequest request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        double duration = request.SourceAudioPaths.Sum(path => NativeMp3Audio.Measure(path).DurationSeconds);
        EncodedPart part = WritePart(request, duration);
        Interlocked.Exchange(ref _lastSize, part.SizeBytes);
        return part;
    }

    /// <summary>Writes a self-describing fake part with the given measured duration.</summary>
    public static EncodedPart WritePart(PartEncodingRequest request, double duration)
    {
        byte[] payload = [.. Encoding.ASCII.GetBytes(Magic), .. BitConverter.GetBytes(duration)];
        Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
        File.WriteAllBytes(request.DestinationPath, payload);
        return new EncodedPart(
            "ogg", "opus", 48000, 1, duration, payload.Length,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["title"] = request.Title,
                ["track"] = request.TrackNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
    }

    private static EncodedPart DefaultInspect(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < Magic.Length + sizeof(double)
            || Encoding.ASCII.GetString(bytes, 0, Magic.Length) != Magic)
        {
            throw new OpusEncodingException("The file is not a scripted Ogg Opus part.");
        }
        double duration = BitConverter.ToDouble(bytes, Magic.Length);
        return new EncodedPart(
            "ogg", "opus", 48000, 1, duration, bytes.Length,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>Routes the catalog and synthesis to two providers, as the real fixture workers need
/// one process mode per operation.</summary>
internal sealed class RoutedProvider(IEdgeSpeechProvider catalog, IEdgeSpeechProvider synth) : IEdgeSpeechProvider
{
    public EdgeCatalogResult Catalog(CancellationToken cancellation) => catalog.Catalog(cancellation);

    public EdgeSynthesisResult Synthesize(
        EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation) =>
        synth.Synthesize(request, settings, cancellation);
}

/// <summary>Collects progress reports and raises an awaitable signal for the first report that
/// satisfies a predicate, which keeps the tests free of polling and sleeps.</summary>
internal sealed class CollectingProgress(Func<ConversionProgress, bool>? signal = null) : IProgress<ConversionProgress>
{
    private readonly List<ConversionProgress> _reports = [];
    private readonly TaskCompletionSource<ConversionProgress> _signalled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<ConversionProgress> Signalled => _signalled.Task;

    public IReadOnlyList<ConversionProgress> Reports
    {
        get
        {
            lock (_reports)
                return _reports.ToArray();
        }
    }

    public void Report(ConversionProgress value)
    {
        lock (_reports)
            _reports.Add(value);
        if (signal?.Invoke(value) == true)
            _signalled.TrySetResult(value);
    }
}

/// <summary>The ready fixture book the conversion tests freeze: two chapters, one attributed
/// character, one unknown passage, and narration between the spans.</summary>
internal static class ReadyBook
{
    public const string ChapterOne = "It began quietly. \"Hello there.\" The room answered. \"Who is it?\" Silence.";
    public const string ChapterTwo = "Later. \"Again.\" End.";

    public const string NarratorVoice = "voice-narrator";
    public const string UnknownVoice = "voice-unknown";
    public const string TomVoice = "voice-tom";

    /// <summary>The attributed passage text of chapter one, which the analysis spans cover.</summary>
    public const string ChapterOneDialogue = "Hello there.";

    /// <summary>The unattributed passage text of chapter one.</summary>
    public const string ChapterOneUnknown = "Who is it?";

    /// <summary>The unattributed passage text of chapter two.</summary>
    public const string ChapterTwoUnknown = "Again";

    /// <summary>
    /// The canned analysis over the imported chapter texts: one attributed character passage and
    /// one unknown passage in chapter one, one unknown passage in chapter two. The spans are
    /// located by the passage text, so they follow the importer's exact extraction.
    /// </summary>
    public static AnalysisResult AnalysisForChapters(IReadOnlyList<Chapter> chapters)
    {
        Chapter first = chapters.Single(chapter => chapter.SpineIndex == 0);
        Chapter second = chapters.Single(chapter => chapter.SpineIndex == 1);
        SourceSpan attributed = Locate(first, ChapterOneDialogue);
        SourceSpan unknown = Locate(first, ChapterOneUnknown);
        SourceSpan secondUnknown = Locate(second, ChapterTwoUnknown);
        return ConversionTestSupport.AnalysisFor(
            ConversionTestSupport.Characters(
                ConversionTestSupport.Character(
                    "1",
                    $"[{ConversionTestSupport.Span(attributed.SpineIndex, attributed.CharStart, attributed.CharEnd)}]",
                    "Tom")),
            $"[{ConversionTestSupport.Span(unknown.SpineIndex, unknown.CharStart, unknown.CharEnd)},"
            + $"{ConversionTestSupport.Span(secondUnknown.SpineIndex, secondUnknown.CharStart, secondUnknown.CharEnd)}]");
    }

    private static SourceSpan Locate(Chapter chapter, string text)
    {
        int start = chapter.Text.IndexOf(text, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException($"The fixture passage '{text}' is not in chapter {chapter.SpineIndex}.");
        return new SourceSpan(chapter.SpineIndex, chapter.SourceHref, start, start + text.Length);
    }

}

/// <summary>
/// A workflow with a live import, a canned analysis, a fresh catalog, and a fully assigned cast
/// over one real fixture EPUB. Every conversion test starts from exactly this ready state.
/// </summary>
internal sealed class ReadyWorkflow
{
    public const string ConversionId = "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f";

    private ReadyWorkflow(BookWorkflow workflow, string epubPath, AnalysisResult analysis, string workRoot)
    {
        Workflow = workflow;
        EpubPath = epubPath;
        Analysis = analysis;
        WorkRoot = workRoot;
    }

    public BookWorkflow Workflow { get; }

    public string EpubPath { get; }

    public AnalysisResult Analysis { get; }

    /// <summary>
    /// The conversion's work root, captured at import. It stays readable after the run because a
    /// completed conversion clears the live import and removes this tree.
    /// </summary>
    public string WorkRoot { get; }

    /// <summary>The DATA root this ready book was imported into: the parent of its work parent.</summary>
    public string DataRoot => Directory.GetParent(Directory.GetParent(WorkRoot)!.FullName)!.FullName;

    /// <summary>
    /// Opens a workflow over an existing DATA root without importing or analyzing. The analyze
    /// delegate throws, so a resume that wrongly reached analysis fails the test instead of
    /// silently re-running the worker.
    /// </summary>
    public static BookWorkflow Open(
        string dataRoot,
        IEdgeSpeechProvider provider,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<SynthesisIdentity>? identitySource = null,
        Action? analyzeRan = null,
        IOpusPartEncoder? encoder = null,
        int exportConcurrency = 4)
    {
        IOpusPartEncoder shared = encoder ?? new ScriptedOpusEncoder();
        return new BookWorkflow(
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            (_, _, _) =>
            {
                analyzeRan?.Invoke();
                throw new InvalidOperationException("An interrupted conversion must resume without analysis.");
            },
            provider,
            outputPolicy,
            requestedConcurrency,
            identitySource,
            exportConcurrency,
            () => shared);
    }

    public static ReadyWorkflow Create(
        string caseDirectory,
        IEdgeSpeechProvider provider,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<SynthesisIdentity>? identitySource = null,
        bool assignVoices = true,
        Action? analyzeRan = null,
        Func<CastRole, string>? voiceIds = null,
        Func<IReadOnlyList<Chapter>, AnalysisResult>? analysisFactory = null,
        IOpusPartEncoder? encoder = null,
        int exportConcurrency = 4)
    {
        IOpusPartEncoder shared = encoder ?? new ScriptedOpusEncoder();
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        AnalysisResult? canned = null;
        var workflow = new BookWorkflow(
            dataRoot,
            () => ConversionId,
            (_, _, _) =>
            {
                analyzeRan?.Invoke();
                return canned!;
            },
            provider,
            outputPolicy,
            requestedConcurrency,
            identitySource,
            exportConcurrency,
            () => shared);

        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
            .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(caseDirectory, "ready.epub");
        workflow.Import(epub);
        string workRoot = workflow.CurrentImport!.WorkRoot;
        canned = analysisFactory?.Invoke(workflow.CurrentImport!.Chapters)
            ?? ReadyBook.AnalysisForChapters(workflow.CurrentImport!.Chapters);
        workflow.Analyze();
        workflow.RefreshCatalog(CancellationToken.None);
        if (assignVoices)
            AssignEveryRole(workflow, voiceIds);
        return new ReadyWorkflow(workflow, epub, canned, workRoot);
    }

    public static void AssignEveryRole(BookWorkflow workflow, Func<CastRole, string>? voiceIds = null)
    {
        foreach (CastRole role in workflow.CastRoles)
        {
            string voiceId = voiceIds?.Invoke(role) ?? role.Kind switch
            {
                CastRoleKind.Narrator => ReadyBook.NarratorVoice,
                CastRoleKind.UnknownSpeaker => ReadyBook.UnknownVoice,
                _ => ReadyBook.TomVoice,
            };
            workflow.AssignVoice(role, new VoiceReference(EdgeProvider.ProviderId, voiceId));
        }
    }

    /// <summary>The catalog every scripted conversion test binds first.</summary>
    public static EdgeCatalogResult Catalog() =>
        ConversionTestSupport.CatalogFor(ReadyBook.NarratorVoice, ReadyBook.UnknownVoice, ReadyBook.TomVoice);

    /// <summary>
    /// Starts a ready conversion, lets exactly the given number of chunks commit, then cancels
    /// while the run is still unfinished. The result is a real interrupted conversion: a valid
    /// snapshot and recovery pair with committed native audio under the DATA root. Parts are held
    /// back until the cancellation lands, so a run whose every chunk commits is interrupted
    /// before it can finalize.
    /// </summary>
    public static async Task<ReadyWorkflow> InterruptAfterCommitsAsync(
        string caseDirectory, int commits, int requestedConcurrency = 1)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        static void WaitForRelease(Task gate) =>
            Assert.True(gate.Wait(TimeSpan.FromSeconds(20)), "The interrupt gate was never released.");
        int calls = 0;
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, cancellation) =>
        {
            if (Interlocked.Increment(ref calls) > commits)
            {
                WaitForRelease(release.Task);
                cancellation.ThrowIfCancellationRequested();
                throw new InvalidOperationException("A cancelled request never completes.");
            }
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, CancellationToken.None);
        });
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) =>
            {
                WaitForRelease(release.Task);
                return ScriptedOpusEncoder.WritePart(request, 0.25);
            },
        };
        ReadyWorkflow ready = Create(
            caseDirectory, provider, requestedConcurrency: requestedConcurrency, encoder: encoder);
        var progress = new CollectingProgress(report =>
            report.Stage == "synthesizing" && report.CompletedChunks >= commits);

        Task run = ready.Workflow.StartConversionAsync(CancellationToken.None, progress);
        try
        {
            bool committed = await Task.WhenAny(progress.Signalled, Task.Delay(TimeSpan.FromSeconds(20)))
                == progress.Signalled;
            Assert.True(committed, $"{commits} chunks never committed before the interrupt timeout.");
            ready.Workflow.CancelConversion();
        }
        finally
        {
            // A failed gate wait must not leave the run blocked on the release gate.
            release.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => run.WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(commits, ready.Workflow.ConversionStatus.CompletedChunks);
        return ready;
    }
}
