using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoneText.App.Analysis;
using StoneText.App.Audio;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Text;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// A workflow with a live import, a canned analysis, a fresh catalog, and a fully assigned cast
/// over one real fixture EPUB. Every conversion test starts from exactly this ready state.
/// </summary>
internal sealed class ReadyWorkflow
{
    public const string ConversionId = "0f0f0f0f-0f0f-0f0f-0f0f-0f0f0f0f0f0f";

    private ReadyWorkflow(BookWorkflow workflow, string epubPath, AnalysisResult analysis, ConversionWorkTree tree)
    {
        Workflow = workflow;
        EpubPath = epubPath;
        Analysis = analysis;
        Tree = tree;
    }

    public BookWorkflow Workflow { get; }

    public string EpubPath { get; }

    public AnalysisResult Analysis { get; }

    /// <summary>
    /// The conversion's work tree, captured at import. It stays readable after the run because a
    /// completed conversion clears the live import and removes this tree, so a test asserts the
    /// durable layout through the same module the product reads it from.
    /// </summary>
    public ConversionWorkTree Tree { get; }

    /// <summary>The DATA root this ready book was imported into: the parent of its work parent.</summary>
    public string DataRoot => Directory.GetParent(Directory.GetParent(Tree.Root)!.FullName)!.FullName;

    /// <summary>
    /// Opens a workflow over an existing DATA root without importing or analyzing. The analyze
    /// delegate throws, so a resume that wrongly reached analysis fails the test instead of
    /// silently re-running the worker.
    /// </summary>
    public static BookWorkflow Open(
        string dataRoot,
        ITtsProvider provider,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<IReadOnlyCollection<string>, SynthesisIdentity>? identitySource = null,
        IReadOnlyList<ITtsProvider>? extraProviders = null,
        string voiceProvider = EdgeProvider.ProviderId,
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
            new TtsProviderRegistry([provider, .. extraProviders ?? []]),
            outputPolicy,
            requestedConcurrency,
            identitySource,
            exportConcurrency,
            () => shared);
    }

    public static ReadyWorkflow Create(
        string caseDirectory,
        ITtsProvider provider,
        OutputPolicy? outputPolicy = null,
        int requestedConcurrency = 2,
        Func<IReadOnlyCollection<string>, SynthesisIdentity>? identitySource = null,
        IReadOnlyList<ITtsProvider>? extraProviders = null,
        string voiceProvider = EdgeProvider.ProviderId,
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
            new TtsProviderRegistry([provider, .. extraProviders ?? []]),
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
        ConversionWorkTree tree = workflow.ReadSnapshot().Import!.Tree;
        canned = analysisFactory?.Invoke(workflow.ReadSnapshot().Import!.Chapters)
            ?? ReadyBook.AnalysisForChapters(workflow.ReadSnapshot().Import!.Chapters);
        workflow.Analyze();
        workflow.RefreshCatalog(CancellationToken.None);
        if (assignVoices)
            AssignEveryRole(workflow, voiceIds, voiceProvider);
        return new ReadyWorkflow(workflow, epub, canned, tree);
    }

    public static void AssignEveryRole(
        BookWorkflow workflow,
        Func<CastRole, string>? voiceIds = null,
        string voiceProvider = EdgeProvider.ProviderId)
    {
        foreach (CastRole role in workflow.ReadSnapshot().Cast.Roles)
        {
            string voiceId = voiceIds?.Invoke(role) ?? role.Kind switch
            {
                CastRoleKind.Narrator => ReadyBook.NarratorVoice,
                CastRoleKind.UnknownSpeaker => ReadyBook.UnknownVoice,
                _ => ReadyBook.TomVoice,
            };
            workflow.AssignVoice(role, new VoiceReference(voiceProvider, voiceId));
        }
    }

    /// <summary>The catalog every scripted conversion test binds first.</summary>
    public static TtsCatalogResult Catalog() =>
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

        Assert.Equal(commits, ready.Workflow.ReadSnapshot().Conversion.CompletedChunks);
        return ready;
    }
}
