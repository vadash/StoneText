using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The casting picker at the application-facing ViewModel seam over the real Edge fixture
/// worker: the preview request reaches the real Synthesize operation with the selected
/// voice into the provider's preview cache folder and only the committed entry is played;
/// exactly one preview runs at a time, a replaced preview's synthesis is really cancelled and
/// its late reply neither plays nor commits, and stopping retains the recording; a saved choice
/// the catalog dropped leaves the table while its title names it, and one the catalog marked
/// unusable stays struck and blocked; a refresh outage
/// keeps the catalog the workflow already held, with no freshness verdict to report; rows carry
/// the gender the view groups on.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class CastingWorkflowTests
{
    private static BookWorkflow ImportedWorkflow(string caseDirectory, ITtsProvider edge)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "55555555-5555-5555-5555-555555555555",
            (_, _, _, _) => throw new InvalidOperationException("the casting slice never runs the analysis"),
            new TtsProviderRegistry(edge));
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "casting.epub");
        workflow.Import(epub);
        return workflow;
    }

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    /// <summary>The provider columns the registry's captured descriptions imply: one per provider,
    /// in registry order, each with a female and a male section.</summary>
    private static string[] DerivedColumns(TtsProviderRegistry providers) =>
        [.. providers.Descriptions.Select(description => description.ProviderId)];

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
    public async Task Preview_synthesizes_the_selected_voice_into_the_preview_cache_and_plays_the_entry()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-preview");
        var recording = new RecordingProvider(
            catalog: new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            synth: new EdgeProvider(EdgeFixtureSupport.Options("synthesize-ok")));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, recording);
        var player = new ScriptedPreviewPlayer();
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(recording), MarshalInline, player, TestSettings.Document(workflow.DataRoot));

        // The catalog read goes through the workflow so the screen starts from it without a
        // background warm-up pass: this test is about the user's own preview recording.
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        casting.SelectedRow = aria;

        await casting.PreviewAsync(aria);

        TtsSynthesisRequest request = recording.Requests.Single();
        Assert.Equal(new VoiceReference("edge", "en-US-AriaNeural"), request.Voice);
        string providerFolder = Path.Combine(workflow.DataRoot, "previews", "edge");
        Assert.StartsWith(providerFolder + Path.DirectorySeparatorChar, request.DestinationPath, StringComparison.Ordinal);
        Assert.EndsWith(".tmp", request.DestinationPath, StringComparison.Ordinal);
        // The real fixture worker wrote the temporary, which the cache renamed into place: the
        // player opened the committed entry and never the temporary.
        string entry = Assert.Single(player.OpenedPaths);
        Assert.StartsWith(providerFolder + Path.DirectorySeparatorChar, entry, StringComparison.Ordinal);
        Assert.True(File.Exists(entry));
        Assert.False(File.Exists(request.DestinationPath));
        Assert.Equal(aria.Reference, casting.PlayingVoice);
        Assert.Null(casting.PreparingVoice);

        // Stopping closes the player, and the cached recording is retained rather than deleted.
        casting.StopPreview();
        Assert.True(player.CloseCount >= 1);
        Assert.True(File.Exists(entry));
        Assert.Null(casting.PlayingVoice);
    }

    [Fact]
    public async Task Starting_a_second_preview_cancels_the_first_which_neither_plays_nor_commits()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-duel");
        // The first voice routes to a real cancellable worker; every other voice completes at once.
        var recording = new RecordingProvider(
            catalog: new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            synth: new VoiceRoutedSynthesis(
                "en-US-AriaNeural",
                firstVoice: new EdgeProvider(EdgeFixtureSupport.Options("cancel-real")),
                rest: new EdgeProvider(EdgeFixtureSupport.Options("synthesize-ok"))));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, recording);
        var player = new ScriptedPreviewPlayer();
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(recording), MarshalInline, player, TestSettings.Document(workflow.DataRoot));

        // The catalog read goes through the workflow so the screen starts from it without a
        // background warm-up pass: this test is about the user's own preview recording.
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");

        Task first = casting.PreviewAsync(aria);
        await recording.RequestSeen.Task;
        string firstTemporary = RequestFor(recording, aria).DestinationPath;
        // The first preview's real worker is running its cancellable task before the second starts.
        await WaitForPartialOutputAsync(firstTemporary + ".part", "the first worker's partial output");

        Task second = casting.PreviewAsync(ryan);
        await second;

        // The first preview settles quietly: cancellation is its own outcome, never a failure.
        await first;
        // Only the second preview ever played and only its entry landed; the first neither played
        // nor committed anything, and the worker discarded its partial output on the cancel path.
        string providerFolder = Path.Combine(workflow.DataRoot, "previews", "edge");
        string secondEntry = Assert.Single(player.OpenedPaths);
        Assert.Equal([secondEntry], Directory.GetFiles(providerFolder));
        Assert.False(File.Exists(firstTemporary));
        Assert.False(File.Exists(firstTemporary + ".part"));
    }

    [Fact]
    public async Task A_late_successful_preview_reply_neither_plays_nor_commits()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-late-reply");
        // The first voice's reply is held until released, then completes successfully, so the
        // casting seam receives a genuinely late successful reply for a replaced preview.
        var gated = new GatedFirstSynthesis(
            gatedVoiceId: "en-US-AriaNeural",
            catalog: new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            synth: new EdgeProvider(EdgeFixtureSupport.Options("synthesize-ok")));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, gated);
        var player = new ScriptedPreviewPlayer();
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(gated), MarshalInline, player, TestSettings.Document(workflow.DataRoot));

        // The catalog read goes through the workflow so the screen starts from it without a
        // background warm-up pass: this test is about the user's own preview recording.
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");

        Task first = casting.PreviewAsync(aria);
        // The gated request must be inside the held reply before the replacement starts, so the
        // late reply is genuinely a successful completion of a replaced preview.
        await gated.GatedRequestSeen.Task;
        string lateTemporary = RequestFor(gated, aria).DestinationPath;
        Task second = casting.PreviewAsync(ryan);
        await second;
        string entry = Assert.Single(player.OpenedPaths);

        gated.Release();
        await first;

        // The late successful reply of the replaced preview never played, and the cancellation
        // check stopped the rename, so only the second preview's entry exists.
        Assert.Equal([entry], player.OpenedPaths);
        Assert.False(File.Exists(lateTemporary));
        string providerFolder = Path.Combine(workflow.DataRoot, "previews", "edge");
        Assert.Equal([entry], Directory.GetFiles(providerFolder));
    }

    [Fact]
    public async Task A_saved_choice_the_catalog_dropped_leaves_the_table_and_the_title_names_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-retention-dropped");
        using var provider = new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        // The narrator holds the choice before the picker ever refreshes; assignments are the
        // workflow's, so the row leaves the table while the assignment stands.
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], new VoiceReference("edge", "en-US-GoneNeural"), CastingChoices.None);
        var casting = TestViewModels.Casting(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        Assert.DoesNotContain(casting.Rows, row => row.VoiceId == "en-US-GoneNeural");
        Assert.Null(casting.SelectedRow);
        Assert.Contains("· holds en-US-GoneNeural", casting.PickerTitle, StringComparison.Ordinal);
        Assert.Equal(
            new VoiceReference("edge", "en-US-GoneNeural"),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment!.Voice);
    }

    [Fact]
    public async Task A_saved_choice_marked_unusable_stays_struck_and_blocked_on_its_row()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-retention-unusable");
        using var provider = new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        workflow.AssignVoice(workflow.ReadSnapshot().Cast.Roles[0], new VoiceReference("edge", "en-GB-SoniaNeural"), CastingChoices.None);
        var casting = TestViewModels.Casting(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

        CastingRowViewModel unusable = Row(casting, "en-GB-SoniaNeural");
        // The row stays in the fixed table, selected and struck, with its reason in the tooltip;
        // only its take and its play control are disabled.
        Assert.Same(unusable, casting.SelectedRow);
        Assert.Equal(VoiceMarkKind.Unavailable, unusable.MarkKind);
        Assert.True(unusable.IsStruck);
        Assert.False(unusable.IsSelectable);
        Assert.Contains("· holds Sonia", casting.PickerTitle, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(unusable.MarkReason));
        Assert.Contains(unusable.MarkReason!, unusable.DetailText, StringComparison.Ordinal);
        Assert.False(unusable.PlayCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_refresh_outage_keeps_the_last_catalog_visible_and_never_marks_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("casting-outage");
        var player = new ScriptedPreviewPlayer();
        var switching = new SwitchingCatalog(
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok")),
            new EdgeProvider(EdgeFixtureSupport.Options("catalog-outage")));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, switching);
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(switching), MarshalInline, player, TestSettings.Document(workflow.DataRoot));
        List<string> failures = [];
        casting.RefreshFailed += failures.Add;

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        Row(casting, "en-US-AriaNeural");
        TtsCatalogResult kept = workflow.ReadSnapshot().Catalog!;

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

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
        var player = new ScriptedPreviewPlayer();
        using var provider = new EdgeProvider(EdgeFixtureSupport.Options("catalog-outage"));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        var casting = TestViewModels.Casting(workflow, new TtsProviderRegistry(provider), MarshalInline, player, TestSettings.Document(workflow.DataRoot));
        string? failure = null;
        casting.RefreshFailed += message => failure = message;

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();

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
        using var provider = new EdgeProvider(EdgeFixtureSupport.Options("catalog-ok"));
        var providers = new TtsProviderRegistry(provider);
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        var player = new ScriptedPreviewPlayer();
        var casting = TestViewModels.Casting(workflow, providers, MarshalInline, player, TestSettings.Document(workflow.DataRoot));

        await casting.RefreshAsync();
        // The derived warm-up this read starts is stopped, so no pass outlives the test.
        casting.StopWarmup();
        // The unknown-accent voices are behind the explicit broadening; the columns cover every
        // offered row.
        casting.IsOtherAccentsEnabled = true;

        // The columns are the provider split of the flat rows: each voice lands exactly once, in
        // the section of its own provider and gender, and accents never move a voice out of it.
        Assert.Equal(
            DerivedColumns(providers),
            casting.PickerColumns.Select(column => column.Provider).ToArray());
        CastingRowViewModel aria = Row(casting, "en-US-AriaNeural");
        CastingRowViewModel ryan = Row(casting, "en-GB-RyanNeural");
        CastingRowViewModel unknown = Row(casting, "xx-XX-NoGenderNeural");
        Assert.Equal(VoiceGender.Female, aria.Gender);
        Assert.Equal(VoiceGender.Male, ryan.Gender);
        Assert.Equal(VoiceGender.Unknown, unknown.Gender);
        CastingPickSectionViewModel edgeFemale = casting.PickerColumns[0].Female;
        CastingPickSectionViewModel edgeMale = casting.PickerColumns[0].Male;
        Assert.Contains(aria, edgeFemale.Rows);
        Assert.Contains(edgeFemale.Rows, row => row.VoiceId == "en-AU-NatashaNeural");
        // A voice with no truthful gender section follows the female voices of its provider.
        Assert.Same(unknown, edgeFemale.Rows[^1]);
        Assert.Contains(ryan, edgeMale.Rows);
        Assert.Equal(
            casting.PickerColumns.SelectMany(column => column.Sections).Sum(section => section.Rows.Count),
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
