using StoneText.App.Edge;
using StoneText.App.Tests.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The casting picker at the application-facing ViewModel seam over the real Edge fixture
/// worker: the exact preview sentence reaches the real Synthesize operation with the selected
/// voice into the conversion's preview area; exactly one preview runs at a time, a replaced
/// preview's synthesis is really cancelled and its late reply neither plays nor commits;
/// a saved choice the catalog dropped or marked unusable stays selected, visible, and blocked;
/// a refresh outage keeps the last catalog visible and stale-marked; rows are grouped by
/// gender with a per-row accent label.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class CastingWorkflowTests
{
    private static BookWorkflow ImportedWorkflow(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = new BookWorkflow(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (_, _, _) => throw new InvalidOperationException("the casting slice never runs the analysis"));
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "casting.epub");
        workflow.Import(epub);
        return workflow;
    }

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Groups.SelectMany(group => group.Rows).Single(row => row.VoiceId == voiceId);

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = TimeSpan.FromSeconds(20);
        var started = DateTimeOffset.UtcNow;
        while (DateTimeOffset.UtcNow - started < deadline)
        {
            if (condition())
                return;
            await Task.Delay(25);
        }
        throw new TimeoutException($"Timed out waiting for {what}.");
    }

    /// <summary>Canned fixture operations finish in about a second; tight IPC budgets turn any
    /// wedged worker into a fast typed failure naming the worker's own stderr instead of a hang.</summary>
    private static EdgeProviderOptions FixtureOptions(string mode) =>
        EdgeCatalogTests.Options(mode) with
        {
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
        };

    [Fact]
    public async Task Preview_sends_the_exact_sentence_with_the_selected_voice_into_the_preview_area()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-preview");
        BookWorkflow workflow = ImportedWorkflow(caseDirectory);
        var recording = new RecordingProvider(
            catalog: new EdgeProvider(FixtureOptions("catalog-ok")),
            synth: new EdgeProvider(FixtureOptions("synthesize-ok")));
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, recording, MarshalInline, player);

        await casting.RefreshAsync();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        aria.IsSelected = true;

        await casting.PreviewAsync(aria);

        EdgeSynthesisRequest request = recording.Requests.Single();
        Assert.Equal("The quick brown fox jumps over the lazy dog.", request.Text);
        Assert.Equal(new VoiceReference("edge", "en-US-AriaNeural"), request.Voice);
        string previewArea = Path.Combine(workflow.CurrentImport!.WorkRoot, "preview");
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
        BookWorkflow workflow = ImportedWorkflow(caseDirectory);
        // The first voice routes to a real cancellable worker; every other voice completes at once.
        var recording = new RecordingProvider(
            catalog: new EdgeProvider(FixtureOptions("catalog-ok")),
            synth: new VoiceRoutedSynthesis(
                "en-US-AriaNeural",
                firstVoice: new EdgeProvider(FixtureOptions("cancel-real")),
                rest: new EdgeProvider(FixtureOptions("synthesize-ok"))));
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, recording, MarshalInline, player);

        await casting.RefreshAsync();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");

        Task first = casting.PreviewAsync(aria);
        await WaitUntilAsync(() => recording.Requests.Any(request => request.Voice == aria.Reference),
            "the first preview request");
        string firstDestination = RequestFor(recording, aria).DestinationPath;
        // The first preview's real worker is running its cancellable task before the second starts.
        await WaitUntilAsync(() => File.Exists(firstDestination + ".part"), "the first worker's partial output");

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
        BookWorkflow workflow = ImportedWorkflow(caseDirectory);
        // The first voice's reply is held until released, then completes successfully, so the
        // casting seam receives a genuinely late successful reply for a replaced preview.
        var gated = new GatedFirstSynthesis(
            gatedVoiceId: "en-US-AriaNeural",
            catalog: new EdgeProvider(FixtureOptions("catalog-ok")),
            synth: new EdgeProvider(FixtureOptions("synthesize-ok")));
        var player = new StubPlayer();
        var casting = new CastingViewModel(workflow, gated, MarshalInline, player);

        await casting.RefreshAsync();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");

        Task first = casting.PreviewAsync(aria);
        // The gated request must be inside the held reply before the replacement starts, so the
        // late reply is genuinely a successful completion of a replaced preview.
        await WaitUntilAsync(() => gated.Requests.Any(request => request.Voice == aria.Reference),
            "the gated preview request");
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

    [Fact]
    public async Task A_saved_choice_missing_from_the_catalog_stays_selected_visible_and_blocked()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-retention-missing");
        BookWorkflow workflow = ImportedWorkflow(caseDirectory);
        var player = new StubPlayer();
        var casting = new CastingViewModel(
            workflow, new EdgeProvider(FixtureOptions("catalog-ok")), MarshalInline, player,
            savedChoice: new VoiceReference("edge", "en-US-GoneNeural"));

        await casting.RefreshAsync();

        CastingRowViewModel retained = Row(casting, "en-US-GoneNeural");
        Assert.True(retained.IsSelected);
        Assert.False(retained.IsAvailable);
        Assert.Contains("no longer in the service catalog", retained.ProblemText, StringComparison.Ordinal);
        // The retained row stays visible in its own group and new use of it is blocked.
        CastingGroupViewModel group = casting.Groups.Single(candidate => candidate.Rows.Contains(retained));
        Assert.Equal("Saved choice", group.Header);
        Assert.False(retained.PlayCommand.CanExecute(null));
        retained.PlayCommand.Execute(null);
        Assert.Empty(player.OpenedPaths);
    }

    [Fact]
    public async Task A_saved_choice_marked_unusable_stays_selected_visible_and_blocked()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-retention-unusable");
        BookWorkflow workflow = ImportedWorkflow(caseDirectory);
        var player = new StubPlayer();
        var casting = new CastingViewModel(
            workflow, new EdgeProvider(FixtureOptions("catalog-ok")), MarshalInline, player,
            savedChoice: new VoiceReference("edge", "en-GB-SoniaNeural"));

        await casting.RefreshAsync();

        // The deprecated voice still comes back, but unusable: it stays selected with its reason.
        CastingRowViewModel sonia = Row(casting, "en-GB-SoniaNeural");
        Assert.True(sonia.IsSelected);
        Assert.False(sonia.IsAvailable);
        Assert.Contains("Deprecated", sonia.ProblemText, StringComparison.Ordinal);
        Assert.False(sonia.PlayCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_refresh_outage_keeps_the_last_catalog_visible_and_marks_it_stale()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-outage");
        BookWorkflow workflow = ImportedWorkflow(caseDirectory);
        var player = new StubPlayer();
        var switching = new SwitchingCatalog(
            new EdgeProvider(FixtureOptions("catalog-ok")),
            new EdgeProvider(FixtureOptions("catalog-outage")));
        var casting = new CastingViewModel(workflow, switching, MarshalInline, player);

        await casting.RefreshAsync();
        Assert.False(casting.IsStale);
        Row(casting, "en-US-AriaNeural");

        await casting.RefreshAsync();

        Assert.True(casting.IsStale);
        Assert.NotEmpty(casting.StaleNotice);
        // The last success stays visible; staleness never implies online availability.
        Row(casting, "en-US-AriaNeural");
        Row(casting, "en-GB-RyanNeural");
    }

    [Fact]
    public async Task The_picker_groups_rows_by_gender_and_labels_each_accent()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-groups");
        BookWorkflow workflow = ImportedWorkflow(caseDirectory);
        var player = new StubPlayer();
        var casting = new CastingViewModel(
            workflow, new EdgeProvider(FixtureOptions("catalog-ok")), MarshalInline, player);

        await casting.RefreshAsync();

        Assert.Equal(
            ["Male voices", "Female voices", "Unknown gender"],
            casting.Groups.Select(group => group.Header).ToArray());
        CastingGroupViewModel male = casting.Groups.Single(group => group.Header == "Male voices");
        CastingGroupViewModel female = casting.Groups.Single(group => group.Header == "Female voices");
        CastingGroupViewModel unknown = casting.Groups.Single(group => group.Header == "Unknown gender");
        Assert.Contains(male.Rows, row => row.VoiceId == "en-GB-RyanNeural");
        Assert.Contains(female.Rows, row => row.VoiceId == "en-US-AriaNeural");
        Assert.Contains(female.Rows, row => row.VoiceId == "en-AU-NatashaNeural");
        // Accents come from the normalized record only: en-US→US, en-GB→UK, everything else unknown.
        Assert.Equal("US accent", Row(casting, "en-US-AriaNeural").AccentLabel);
        Assert.Equal("UK accent", Row(casting, "en-GB-RyanNeural").AccentLabel);
        Assert.Equal("unknown accent", Row(casting, "en-AU-NatashaNeural").AccentLabel);
        Assert.Contains(unknown.Rows, row => row.VoiceId == "xx-XX-NoGenderNeural");
    }

    private static void MarshalInline(Action action) => action();

    private static EdgeSynthesisRequest RequestFor(RecordingProvider provider, CastingRowViewModel row) =>
        provider.Requests.Single(request => request.Voice == row.Reference);

    private static EdgeSynthesisRequest RequestFor(GatedFirstSynthesis provider, CastingRowViewModel row) =>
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
    private sealed class RecordingProvider(IEdgeSpeechProvider catalog, IEdgeSpeechProvider synth) : IEdgeSpeechProvider
    {
        public List<EdgeSynthesisRequest> Requests { get; } = [];

        public EdgeCatalogResult Catalog(CancellationToken cancellation) => catalog.Catalog(cancellation);

        public EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
        {
            Requests.Add(request);
            return synth.Synthesize(request, settings, cancellation);
        }
    }

    /// <summary>Routes one designated voice through a real cancellable worker and every other
    /// voice through an immediately completing worker. Routing keys on the voice, never on call
    /// order: the synthesis delegates of two previews may start in either order.</summary>
    private sealed class VoiceRoutedSynthesis(string routedVoiceId, IEdgeSpeechProvider firstVoice, IEdgeSpeechProvider rest) : IEdgeSpeechProvider
    {
        public EdgeCatalogResult Catalog(CancellationToken cancellation) => rest.Catalog(cancellation);

        public EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation) =>
            request.Voice.VoiceId == routedVoiceId
                ? firstVoice.Synthesize(request, settings, cancellation)
                : rest.Synthesize(request, settings, cancellation);
    }

    /// <summary>Holds the designated voice's synthesis reply until released, then completes it
    /// successfully, so the casting seam receives a genuinely late successful reply for a
    /// replaced preview. Keyed on the voice, never on call order.</summary>
    private sealed class GatedFirstSynthesis(string gatedVoiceId, IEdgeSpeechProvider catalog, IEdgeSpeechProvider synth) : IEdgeSpeechProvider
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<EdgeSynthesisRequest> Requests { get; } = [];

        public void Release() => _gate.TrySetResult();

        public EdgeCatalogResult Catalog(CancellationToken cancellation) => catalog.Catalog(cancellation);

        // The interface is synchronous like the provider; the gate waits inside the synthesis
        // task, so blocking there is safe.
        public EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation)
        {
            Requests.Add(request);
            return request.Voice.VoiceId == gatedVoiceId
                ? GatedCore(request, settings).GetAwaiter().GetResult()
                : synth.Synthesize(request, settings, cancellation);
        }

        private async Task<EdgeSynthesisResult> GatedCore(EdgeSynthesisRequest request, EdgeSynthesisSettings settings)
        {
            // The ct of a replaced preview is already cancelled; the reply must still arrive late
            // and successful, so this call deliberately ignores it.
            await _gate.Task;
            return synth.Synthesize(request, settings, CancellationToken.None);
        }
    }

    /// <summary>The first Catalog call succeeds; every later one fails with the canned outage.</summary>
    private sealed class SwitchingCatalog(IEdgeSpeechProvider first, IEdgeSpeechProvider rest) : IEdgeSpeechProvider
    {
        private int _catalogs;

        public EdgeCatalogResult Catalog(CancellationToken cancellation) =>
            _catalogs++ == 0 ? first.Catalog(cancellation) : rest.Catalog(cancellation);

        public EdgeSynthesisResult Synthesize(EdgeSynthesisRequest request, EdgeSynthesisSettings settings, CancellationToken cancellation) =>
            first.Synthesize(request, settings, cancellation);
    }
}
