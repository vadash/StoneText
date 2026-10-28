using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The casting picker at the application-facing ViewModel seam over the real Edge fixture
/// worker: the preview request reaches the real Synthesize operation with the selected
/// voice into the conversion's preview area; exactly one preview runs at a time, a replaced
/// preview's synthesis is really cancelled and its late reply neither plays nor commits;
/// a saved choice the catalog dropped or marked unusable stays selected, visible, and blocked;
/// a refresh outage keeps the catalog the workflow already held, with no freshness verdict to
/// report; rows carry the gender the view groups on.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastingWorkflowTests
{
    private static BookWorkflow ImportedWorkflow(string caseDirectory, ITtsProvider edge)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (_, _, _) => throw new InvalidOperationException("the casting slice never runs the analysis"),
            new TtsProviderRegistry(edge));
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "casting.epub");
        workflow.Import(epub);
        return workflow;
    }

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    /// <summary>Canned fixture operations finish in about a second; tight IPC budgets turn any
    /// wedged worker into a fast typed failure naming the worker's own stderr instead of a hang.</summary>
    private static EdgeProviderOptions FixtureOptions(string mode) =>
        EdgeCatalogTests.Options(mode) with
        {
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
        };

    /// <summary>Waits for the real cancellable worker's partial output: an external process's
    /// progress has no in-process signal, so the deterministic observation is the file-system
    /// event itself, not a delay poll.</summary>
    private static async Task WaitForPartialOutputAsync(string path, string what)
    {
        if (File.Exists(path))
            return;
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemWatcher(
            Path.GetDirectoryName(path)!, Path.GetFileName(path));
        watcher.Created += (_, _) => seen.TrySetResult();
        watcher.EnableRaisingEvents = true;
        if (File.Exists(path))
            return;
        Task settled = await Task.WhenAny(seen.Task, Task.Delay(TimeSpan.FromSeconds(20))).ConfigureAwait(true);
        if (settled != seen.Task)
            throw new TimeoutException($"Timed out waiting for {what}.");
    }

    [Fact]
    public async Task Preview_sends_the_selected_voice_into_the_preview_area()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-preview");
        var recording = new RecordingProvider(
            catalog: new EdgeProvider(FixtureOptions("catalog-ok")),
            synth: new EdgeProvider(FixtureOptions("synthesize-ok")));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, recording);
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(recording), MarshalInline, player);

        await casting.RefreshAsync();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        casting.SelectedRow = aria;

        await casting.PreviewAsync(aria);

        TtsSynthesisRequest request = recording.Requests.Single();
        Assert.Equal(new VoiceReference("edge", "en-US-AriaNeural"), request.Voice);
        string previewArea = workflow.ReadSnapshot().Import!.Tree.PreviewDirectory;
        Assert.StartsWith(previewArea, request.DestinationPath, StringComparison.Ordinal);
        // The real fixture worker synthesized into the preview area and the player opened it.
        Assert.True(File.Exists(request.DestinationPath));
        Assert.Equal([request.DestinationPath], player.OpenedPaths);

        // Stopping releases the file through the player before the deletion, and deletion succeeds.
        casting.StopPreview();
        Assert.True(player.CloseCount >= 1);
        Assert.False(File.Exists(request.DestinationPath));
    }

    [Fact]
    public async Task Starting_a_second_preview_cancels_the_first_which_neither_plays_nor_commits()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-duel");
        // The first voice routes to a real cancellable worker; every other voice completes at once.
        var recording = new RecordingProvider(
            catalog: new EdgeProvider(FixtureOptions("catalog-ok")),
            synth: new VoiceRoutedSynthesis(
                "en-US-AriaNeural",
                firstVoice: new EdgeProvider(FixtureOptions("cancel-real")),
                rest: new EdgeProvider(FixtureOptions("synthesize-ok"))));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, recording);
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(recording), MarshalInline, player);

        await casting.RefreshAsync();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");

        Task first = casting.PreviewAsync(aria);
        await recording.RequestSeen.Task;
        string firstDestination = RequestFor(recording, aria).DestinationPath;
        // The first preview's real worker is running its cancellable task before the second starts.
        await WaitForPartialOutputAsync(firstDestination + ".part", "the first worker's partial output");

        Task second = casting.PreviewAsync(ryan);
        await second;

        // The first preview settles quietly: cancellation is its own outcome, never a failure.
        await first;
        // Only the second preview ever played; the first neither played nor committed anything.
        Assert.Equal([RequestFor(recording, ryan).DestinationPath], player.OpenedPaths);
        Assert.False(File.Exists(firstDestination));
        // The worker observed the cancellation through the real cancel path, which discards the
        // partial output; a completed synthesis would have left the committed file behind.
        Assert.False(File.Exists(firstDestination + ".part"));
    }

    [Fact]
    public async Task A_late_successful_preview_reply_neither_plays_nor_commits()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-late-reply");
        // The first voice's reply is held until released, then completes successfully, so the
        // casting seam receives a genuinely late successful reply for a replaced preview.
        var gated = new GatedFirstSynthesis(
            gatedVoiceId: "en-US-AriaNeural",
            catalog: new EdgeProvider(FixtureOptions("catalog-ok")),
            synth: new EdgeProvider(FixtureOptions("synthesize-ok")));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, gated);
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(gated), MarshalInline, player);

        await casting.RefreshAsync();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");

        Task first = casting.PreviewAsync(aria);
        // The gated request must be inside the held reply before the replacement starts, so the
        // late reply is genuinely a successful completion of a replaced preview.
        await gated.GatedRequestSeen.Task;
        Task second = casting.PreviewAsync(ryan);
        await second;
        Assert.Equal([RequestFor(gated, ryan).DestinationPath], player.OpenedPaths);

        gated.Release();
        await first;

        // The late successful reply of the replaced preview never played and committed nothing.
        Assert.Equal([RequestFor(gated, ryan).DestinationPath], player.OpenedPaths);
        string lateDestination = RequestFor(gated, aria).DestinationPath;
        Assert.False(File.Exists(lateDestination));
    }

    [Theory]
    [InlineData("en-US-GoneNeural")] // dropped from the service catalog entirely
    [InlineData("en-GB-SoniaNeural")] // still returned, marked unusable
    public async Task A_saved_choice_the_catalog_dropped_or_marked_unusable_stays_selected_visible_and_blocked(string voiceId)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory($"casting-retention-{voiceId}");
        var provider = new EdgeProvider(FixtureOptions("catalog-ok"));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        // The narrator holds the choice before the picker ever refreshes; assignments are the
        // workflow's, so retention follows them.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], new VoiceReference("edge", voiceId));
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(provider), MarshalInline, player);

        await casting.RefreshAsync();

        CastingRowViewModel retained = Row(casting, voiceId);
        // The retained row is the selection, stays visible in the flat rows, and new use of it
        // is blocked.
        Assert.Same(retained, casting.SelectedRow);
        Assert.False(retained.IsAvailable);
        Assert.False(string.IsNullOrEmpty(retained.ProblemText));
        Assert.Contains(retained, casting.Rows);
        Assert.False(retained.PlayCommand.CanExecute(null));
        retained.PlayCommand.Execute(null);
        Assert.Empty(player.OpenedPaths);
    }

    [Fact]
    public async Task A_refresh_outage_keeps_the_last_catalog_visible_and_never_marks_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-outage");
        var player = new StubPlayer();
        var switching = new SwitchingCatalog(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new EdgeProvider(FixtureOptions("catalog-outage")));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, switching);
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(switching), MarshalInline, player);
        List<string> failures = [];
        casting.RefreshFailed += failures.Add;

        await casting.RefreshAsync();
        Row(casting, "en-US-AriaNeural");
        TtsCatalogResult kept = workflow.ReadSnapshot().Catalog!;

        await casting.RefreshAsync();

        // The failed read keeps the catalog the workflow already held, so every voice the screen
        // showed stays offered, and the screen says nothing about a voice needing a fresher
        // catalog to be trusted.
        Assert.Empty(failures);
        Row(casting, "en-US-AriaNeural");
        Row(casting, "en-GB-RyanNeural");
        Assert.Same(kept, workflow.ReadSnapshot().Catalog);
    }

    [Fact]
    public async Task A_first_fetch_outage_fails_visibly_with_no_catalog_to_keep()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-first-fetch-failure");
        var player = new StubPlayer();
        var provider = new EdgeProvider(FixtureOptions("catalog-outage"));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(provider), MarshalInline, player);
        string? failure = null;
        casting.RefreshFailed += message => failure = message;

        await casting.RefreshAsync();

        // No catalog existed to keep: the failure surfaces with the provider's reason (the app
        // shows it as a dialog) and the picker stays empty, because nothing was ever read.
        Assert.Empty(casting.Rows);
        Assert.Null(workflow.ReadSnapshot().Catalog);
        Assert.False(workflow.ReadSnapshot().Cast.Readiness.Complete);
        Assert.NotNull(failure);
        Assert.Contains("could not be retrieved", failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_picker_columns_carry_each_voice_once_in_its_gender_column()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-groups");
        var provider = new EdgeProvider(FixtureOptions("catalog-ok"));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, new TtsProviderRegistry(provider), MarshalInline, player);

        await casting.RefreshAsync();
        // The unknown-accent voices are behind the explicit broadening; the columns cover every
        // offered row.
        casting.IsOtherAccentsEnabled = true;

        // The columns are the provider-then-gender split of the flat rows: each voice lands
        // exactly once, in the column of its own provider and gender, and accents never move
        // a voice out of that column.
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");
        CastingRowViewModel unknown = Row(casting, "xx-XX-NoGenderNeural");
        Assert.Equal(VoiceGender.Female, aria.Gender);
        Assert.Equal(VoiceGender.Male, ryan.Gender);
        Assert.Equal(VoiceGender.Unknown, unknown.Gender);
        CastingPickColumnViewModel edgeFemale = casting.PickerColumns[0];
        CastingPickColumnViewModel edgeMale = casting.PickerColumns[1];
        Assert.Contains(aria, edgeFemale.Rows);
        Assert.Contains(edgeFemale.Rows, row => row.VoiceId == "en-AU-NatashaNeural");
        // A voice with no truthful gender column follows the female voices of its provider.
        Assert.Same(unknown, edgeFemale.Rows[^1]);
        Assert.Contains(ryan, edgeMale.Rows);
        Assert.Empty(casting.PickerColumns[2].Rows);
        Assert.Empty(casting.PickerColumns[3].Rows);
        Assert.Equal(
            casting.PickerColumns.SelectMany(column => column.Rows).Count(),
            casting.Rows.Count);
        Assert.Equal(
            casting.Rows.Count,
            casting.Rows.Select(row => row.VoiceId).Distinct().Count());
    }

    private static void MarshalInline(Action action) => action();

    private static TtsSynthesisRequest RequestFor(RecordingProvider provider, CastingRowViewModel row) =>
        provider.Requests.Single(request => request.Voice == row.Reference);

    private static TtsSynthesisRequest RequestFor(GatedFirstSynthesis provider, CastingRowViewModel row) =>
        provider.Requests.Single(request => request.Voice == row.Reference);

    /// <summary>The stub player bound at the playback seam: it records opens and closes and never touches media.</summary>
    private sealed class StubPlayer : IPreviewPlayer
    {
        public List<string> OpenedPaths { get; } = [];

        public int CloseCount { get; private set; }

        public event Action<string>? OpenFailed;

        public void FailOpen(string message) => OpenFailed?.Invoke(message);

        public void Open(string path) => OpenedPaths.Add(path);

        public void Play()
        {
        }

        public void Close() => CloseCount++;
    }

    /// <summary>Records every synthesis request at the casting seam, then runs the real provider.</summary>
    private sealed class RecordingProvider(ITtsProvider catalog, ITtsProvider synth) : ITtsProvider
    {
        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        /// <summary>Completes when the first request reaches the provider; a deterministic
        /// replacement for polling the request list.</summary>
        public TaskCompletionSource RequestSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<TtsSynthesisRequest> Requests { get; } = [];

        public TtsCatalogResult Catalog(CancellationToken cancellation) => catalog.Catalog(cancellation);

        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            Requests.Add(request);
            RequestSeen.TrySetResult();
            return synth.Synthesize(request, settings, cancellation);
        }
    }

    /// <summary>Routes one designated voice through a real cancellable worker and every other
    /// voice through an immediately completing worker. Routing keys on the voice, never on call
    /// order: the synthesis delegates of two previews may start in either order.</summary>
    private sealed class VoiceRoutedSynthesis(string routedVoiceId, ITtsProvider firstVoice, ITtsProvider rest) : ITtsProvider
    {
        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) => rest.Catalog(cancellation);

        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            request.Voice.VoiceId == routedVoiceId
                ? firstVoice.Synthesize(request, settings, cancellation)
                : rest.Synthesize(request, settings, cancellation);
    }

    /// <summary>Holds the designated voice's synthesis reply until released, then completes it
    /// successfully, so the casting seam receives a genuinely late successful reply for a
    /// replaced preview. Keyed on the voice, never on call order.</summary>
    private sealed class GatedFirstSynthesis(string gatedVoiceId, ITtsProvider catalog, ITtsProvider synth) : ITtsProvider
    {
        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the gated voice's request has arrived and is about to wait
        /// inside the held reply; a deterministic replacement for polling the request list.</summary>
        public TaskCompletionSource GatedRequestSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<TtsSynthesisRequest> Requests { get; } = [];

        public void Release() => _gate.TrySetResult();

        public TtsCatalogResult Catalog(CancellationToken cancellation) => catalog.Catalog(cancellation);

        // The interface is synchronous like the provider; the gate waits inside the synthesis
        // task, so blocking there is safe.
        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            Requests.Add(request);
            if (request.Voice.VoiceId != gatedVoiceId)
                return synth.Synthesize(request, settings, cancellation);
            GatedRequestSeen.TrySetResult();
            return GatedCore(request, settings).GetAwaiter().GetResult();
        }

        private async Task<TtsSynthesisResult> GatedCore(TtsSynthesisRequest request, TtsSynthesisSettings settings)
        {
            // The ct of a replaced preview is already cancelled; the reply must still arrive late
            // and successful, so this call deliberately ignores it.
            await _gate.Task;
            return synth.Synthesize(request, settings, CancellationToken.None);
        }
    }

    /// <summary>The first Catalog call succeeds; every later one fails with the canned outage.</summary>
    private sealed class SwitchingCatalog(ITtsProvider first, ITtsProvider rest) : ITtsProvider
    {
        private int _catalogs;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            _catalogs++ == 0 ? first.Catalog(cancellation) : rest.Catalog(cancellation);

        public TtsSynthesisResult Synthesize(TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            first.Synthesize(request, settings, cancellation);
    }
}
