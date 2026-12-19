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
        int exportConcurrency = 4,
        ISampleDecoder? sampleDecoder = null,
        Func<TimeSpan, CancellationToken, Task>? retryDelay = null,
        Func<DateTimeOffset>? clock = null,
        Func<ISynthesisTranscriber?>? createSynthesisTranscriber = null)
    {
        IOpusPartEncoder shared = encoder ?? new ScriptedOpusEncoder();
        return BookWorkflowFixture.Open(
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) =>
            {
                analyzeRan?.Invoke();
                throw new InvalidOperationException("An interrupted conversion must resume without analysis.");
            },
            new TtsProviderRegistry(WithOfflineFallback([provider, .. extraProviders ?? []])),
            outputPolicy,
            requestedConcurrency,
            identitySource,
            exportConcurrency,
            () => shared,
            sampleDecoder: sampleDecoder,
            retryDelay: retryDelay ?? ZeroRetryDelay,
            clock: clock,
            createSynthesisTranscriber: createSynthesisTranscriber);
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
        int exportConcurrency = 4,
        Func<string>? conversionIdSource = null,
        ISampleDecoder? sampleDecoder = null,
        Func<TimeSpan, CancellationToken, Task>? retryDelay = null,
        Func<DateTimeOffset>? clock = null,
        Func<EpubBuilder, EpubBuilder>? bookBuilder = null,
        Func<ISynthesisTranscriber?>? createSynthesisTranscriber = null)
    {
        IOpusPartEncoder shared = encoder ?? new ScriptedOpusEncoder();
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        AnalysisResult? canned = null;
        // The two fixed fallback rows only take an offline voice, so a ready book needs one
        // offline provider wired even when every speaking role speaks through Edge. A caller that
        // already brought an offline provider (the Phonon tests) supplies the fallback voices too.
        var registry = new TtsProviderRegistry(WithOfflineFallback([provider, .. extraProviders ?? []]));
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            conversionIdSource ?? (() => ConversionId),
            (_, _, _, _) =>
            {
                analyzeRan?.Invoke();
                return canned!;
            },
            registry,
            outputPolicy,
            requestedConcurrency,
            identitySource,
            exportConcurrency,
            () => shared,
            sampleDecoder: sampleDecoder,
            retryDelay: retryDelay ?? ZeroRetryDelay,
            clock: clock,
            createSynthesisTranscriber: createSynthesisTranscriber);

        EpubBuilder builder = bookBuilder?.Invoke(EpubBuilder.Book())
            ?? EpubBuilder.Book()
                .AddChapter("Text/ch01.xhtml", ReadyBook.ChapterOne)
                .AddChapter("Text/ch02.xhtml", ReadyBook.ChapterTwo)
                .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml");
        string epub = builder.Build(caseDirectory, "ready.epub");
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

    /// <summary>
    /// Adds the fixture's offline provider when the caller wired none: the two fixed fallback rows
    /// only take an offline voice, so every ready book needs one whatever its speaking roles use.
    /// </summary>
    private static ITtsProvider[] WithOfflineFallback(ITtsProvider[] wired) =>
        wired.Any(held => held.Describe().ProviderId == ScriptedProviderDescriptions.WavProviderId)
            ? wired
            : [.. wired, ScriptedProviderDescriptions.OfflineCastingProvider()];

    /// <summary>
    /// Assigns every cast role. A caller that names voices names one for every row, the two
    /// fallback rows included. Without a delegate the ordinary rows cast from the caller's
    /// provider, and each fallback row takes the first catalog voice of its gender the workflow
    /// accepts, so the fixture obeys the fallback rule instead of restating it. A catalog with no
    /// acceptable fallback voice fails here by name, because a ready book has no unassigned row.
    /// </summary>
    public static void AssignEveryRole(
        BookWorkflow workflow,
        Func<CastRole, string>? voiceIds = null,
        string voiceProvider = EdgeProvider.ProviderId)
    {
        IReadOnlyList<CastRole> roles = workflow.ReadSnapshot().Cast.Roles;
        // Ordinary rows first, so the fallback rows can steer clear of every voice already held:
        // the two fallback reservations must never collide with a speaking role's voice.
        foreach (CastRole role in roles.Where(role => role.Kind is not (CastRoleKind.FallbackFemale or CastRoleKind.FallbackMale)))
        {
            if (voiceIds is not null)
            {
                workflow.AssignVoice(role, new VoiceReference(voiceProvider, voiceIds(role)), CastingChoices.None);
                continue;
            }
            if (role.Kind is not (CastRoleKind.FallbackFemale or CastRoleKind.FallbackMale))
            {
                string voiceId = role.Kind switch
                {
                    CastRoleKind.Narrator => ReadyBook.NarratorVoice,
                    CastRoleKind.UnknownSpeaker => ReadyBook.UnknownVoice,
                    _ => ReadyBook.TomVoice,
                };
                workflow.AssignVoice(role, new VoiceReference(voiceProvider, voiceId), CastingChoices.None);
            }
        }
        foreach (CastRole role in roles.Where(role => role.Kind is CastRoleKind.FallbackFemale or CastRoleKind.FallbackMale))
            AssignFallbackVoice(workflow, role);
    }

    /// <summary>
    /// Gives one fallback row the first catalog voice of its gender the workflow accepts. The
    /// acceptance is the workflow's own fallback rule, so this helper never has to restate it.
    /// </summary>
    private static void AssignFallbackVoice(BookWorkflow workflow, CastRole role)
    {
        VoiceGender gender = role.Kind == CastRoleKind.FallbackFemale ? VoiceGender.Female : VoiceGender.Male;
        IReadOnlyList<VoiceCatalogRecord> records = workflow.ReadSnapshot().Catalog?.Records ?? [];
        // A voice a speaking role already holds is not a fallback candidate: assigning it would
        // take the voice away from that role, and a ready book has no unassigned row.
        VoiceReference[] held = workflow.ReadSnapshot().Cast.RoleStates
            .Where(state => state.Role.RoleKey != role.RoleKey && state.Assignment is not null)
            .Select(state => state.Assignment!.Voice)
            .ToArray();
        ArgumentException? refusal = null;
        string preferredId = role.Kind == CastRoleKind.FallbackFemale
            ? ScriptedProviderDescriptions.FemaleFallbackVoice
            : ScriptedProviderDescriptions.MaleFallbackVoice;
        foreach (VoiceCatalogRecord record in records
            .Where(record => record.Gender == gender && !held.Contains(record.Reference))
            .OrderByDescending(record => record.Reference.VoiceId == preferredId))
        {
            try
            {
                workflow.AssignVoice(role, record.Reference, CastingChoices.None);
                return;
            }
            catch (ArgumentException error)
            {
                refusal = error;
            }
        }
        throw new InvalidOperationException(
            $"The fixture catalog offers no {gender} fallback voice for the {role.DisplayName} row.",
            refusal);
    }

    /// <summary>
    /// The zero-delay retry delegate every ready workflow uses by default, so no conversion test
    /// waits out the real online backoff unless it opts into inspecting the delays.
    /// </summary>
    private static readonly Func<TimeSpan, CancellationToken, Task> ZeroRetryDelay =
        static (_, _) => Task.CompletedTask;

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
        var provider = new ScriptedProvider(
            ReadyWorkflow.Catalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) > commits)
                {
                    WaitForRelease(release.Task);
                    cancellation.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("A cancelled request never completes.");
                }
                return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                    request, settings, CancellationToken.None);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(requestedConcurrency));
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
        // The commit report is the in-memory fact and the native file lands before it, but the
        // test reads the work tree through a separate handle. Wait briefly for the files the
        // count names, so a caller stamps the committed set rather than a directory that has
        // not caught up with the report that woke it.
        DateTime nativeDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (Directory.GetFiles(ready.Tree.Native, "*.mp3").Length < commits
            && DateTime.UtcNow < nativeDeadline)
        {
            Thread.Sleep(10);
        }
        return ready;
    }
}
