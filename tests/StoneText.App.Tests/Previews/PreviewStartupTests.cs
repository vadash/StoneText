using StoneText.App.Activity;
using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// The startup catalog read and the warm-up it starts, at the Casting screen's own seam over a
/// scripted provider and a real workflow: the read needs no imported book, fills the derived
/// preview cache, a later refresh after an import warms again, and opening Casting refills a
/// deliberately deleted entry from the newest completed read, or warms nothing when that read
/// filled nothing.
/// </summary>
public sealed class PreviewStartupTests
{
    private static readonly VoiceReference Aria = new("edge", "en-US-AriaNeural");
    private static readonly VoiceReference Ryan = new("edge", "en-GB-RyanNeural");
    private static readonly VoiceReference Sonia = new("edge", "en-GB-SoniaNeural");

    [Fact]
    public async Task Startup_refresh_reads_the_catalog_without_an_import_and_warms_the_cache()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("startup-warmup");
        ScriptedProvider provider = Provider(Aria, Ryan);
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        Assert.False(workflow.ReadSnapshot().HasImport);

        await casting.StartupRefreshAsync();
        await casting.WaitForWarmupAsync();

        Assert.NotNull(workflow.ReadSnapshot().Catalog);
        Assert.Equal(1, provider.CatalogCalls);
        Assert.False(casting.IsWarmingUp);
        Assert.Equal("", casting.WarmupProgressText);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Equal(2, EntryFiles(workflow.DataRoot, "edge"));
    }

    [Fact]
    public async Task A_later_refresh_after_an_import_warms_again()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("refresh-warmup");
        ScriptedProvider provider = Provider(Aria, Ryan, Sonia);
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "startup.epub");
        workflow.Import(epub);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.StartupRefreshAsync();
        await casting.WaitForWarmupAsync();

        Assert.Equal(3, provider.Requests.Count);
        Assert.Equal(3, EntryFiles(workflow.DataRoot, "edge"));

        // The cache is derived: deleting an entry costs one warm-up pass, and the later refresh
        // the user asks for is that pass.
        string deleted = Directory.GetFiles(ProviderFolder(workflow.DataRoot, "edge"))[0];
        File.Delete(deleted);

        await casting.RefreshAsync();
        await casting.WaitForWarmupAsync();

        Assert.Equal(2, provider.CatalogCalls);
        Assert.Equal(4, provider.Requests.Count);
        Assert.Equal(3, EntryFiles(workflow.DataRoot, "edge"));
    }

    [Fact]
    public async Task Opening_casting_refills_a_deleted_entry_from_the_last_completed_read()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("opened-warmup");
        ScriptedProvider provider = Provider(Aria, Ryan);
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.StartupRefreshAsync();
        await casting.WaitForWarmupAsync();

        Assert.Equal(2, provider.Requests.Count);
        string deleted = Directory.GetFiles(ProviderFolder(workflow.DataRoot, "edge"))[0];
        File.Delete(deleted);

        casting.NotifyCastingOpened();
        await casting.WaitForWarmupAsync();

        // The pass covers exactly the last read's missing entry: no catalog read, one recording.
        Assert.Equal(1, provider.CatalogCalls);
        Assert.Equal(3, provider.Requests.Count);
        Assert.Equal(2, EntryFiles(workflow.DataRoot, "edge"));
    }

    [Fact]
    public async Task A_held_voice_is_warmed_even_when_the_accent_selection_excludes_it()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("held-warmup");
        VoiceReference inuk = new("edge", "iu-Cans-CA-SiqiniqNeural");
        ScriptedProvider provider = ProviderWithAccents((Aria, VoiceAccent.Us), (inuk, VoiceAccent.Unknown));
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.StartupRefreshAsync();
        await casting.WaitForWarmupAsync();

        // The default selection admits US and UK; the unknown accent is not warmed while unheld.
        Assert.Single(provider.Requests);
        Assert.Equal(1, EntryFiles(workflow.DataRoot, "edge"));

        CastRole narrator = workflow.ReadSnapshot().Cast.Roles
            .Single(role => role.Kind == CastRoleKind.Narrator);
        workflow.AssignVoice(narrator, inuk, CastingChoices.None);

        casting.NotifyCastingOpened();
        await casting.WaitForWarmupAsync();

        // The hold outranks the accent selection, so the voice's audition is ready for its role.
        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains(provider.Requests, request => request.Voice == inuk);
        Assert.Equal(2, EntryFiles(workflow.DataRoot, "edge"));
    }

    [Fact]
    public async Task A_running_pass_keeps_the_selection_it_started_with()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("sampled-warmup");
        VoiceReference ryan = new("edge", "en-GB-RyanNeural");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedProvider provider = new(
            CatalogWithAccents((Aria, VoiceAccent.Us), (ryan, VoiceAccent.Uk)),
            (request, settings, cancellation) =>
            {
                if (request.Voice == Aria)
                {
                    entered.TrySetResult();
                    release.Task.Wait(cancellation);
                }
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.StartupRefreshAsync();
        await entered.Task;

        // The pass already took US and UK; narrowing while it runs must not rewrite its work.
        casting.IsUkAccentEnabled = false;
        release.TrySetResult();
        await casting.WaitForWarmupAsync();

        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains(provider.Requests, request => request.Voice == ryan);
        Assert.Equal(2, EntryFiles(workflow.DataRoot, "edge"));
    }

    [Fact]
    public async Task A_running_pass_blocks_the_accent_selection_until_the_pass_is_idle()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("warmup-accent-lock");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedProvider provider = new(
            CatalogWithAccents((Aria, VoiceAccent.Us)),
            (request, settings, cancellation) =>
            {
                entered.TrySetResult();
                release.Task.Wait(cancellation);
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.StartupRefreshAsync();
        await entered.Task.WaitAsync(Wait);

        // The pass owns the accent selection while it runs, but the cast is still editable and the
        // name filter still narrows the rows the pass does not rewrite.
        Assert.True(casting.IsWarmingUp);
        Assert.True(casting.IsEditable);
        Assert.False(casting.IsAccentSelectionEditable);

        release.TrySetResult();
        await casting.WaitForWarmupAsync();

        Assert.False(casting.IsWarmingUp);
        Assert.True(casting.IsAccentSelectionEditable);
    }

    [Fact]
    public async Task A_warmup_failure_marks_the_row_and_the_pass_reports_one_skipped_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("warmup-row-failure");
        int rejected = 0;
        ScriptedProvider provider = new(
            CatalogWithAccents((Aria, VoiceAccent.Us), (Ryan, VoiceAccent.Uk)),
            (request, settings, cancellation) =>
            {
                if (request.Voice == Ryan && Interlocked.Exchange(ref rejected, 1) == 0)
                {
                    throw new TtsFailedException(
                        "The service rejected the request.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.InvalidRequest);
                }
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        BookWorkflow workflow = ImportedWorkflow(caseDirectory, provider);
        var dock = new ActivityDockViewModel(MarshalInline, workflow.DataRoot);
        dock.IsExpanded = false;
        var casting = new CastingViewModel(
            workflow,
            new TtsProviderRegistry(provider),
            MarshalInline,
            new ScriptedPreviewPlayer(),
            TestSettings.Document(workflow.DataRoot),
            dock);
        casting.WarningRecorded += message =>
            dock.Note(ActivityKind.Warning, ActivityScope.Casting, message);
        casting.FailureRecorded += message =>
            dock.NoteFailure(ActivityScope.Casting, message);

        await casting.RefreshAsync();
        await casting.WaitForWarmupAsync();

        CastingRowViewModel ryan = Row(casting, Ryan);
        Assert.True(ryan.HasPreviewFailure);
        Assert.Contains("Preview failed: The service rejected the request.", ryan.DetailText);
        Assert.Contains("Preview failed: The service rejected the request.", ryan.AccessibleName);
        Assert.True(ryan.IsSelectable);
        // The pass reports its skipped voices once, by voice, and never with the per-voice reason
        // that belongs on the row.
        Assert.Contains(Ryan.VoiceId, casting.CastingFailureText);
        Assert.DoesNotContain("The service rejected the request.", casting.CastingFailureText);
        Assert.DoesNotContain(Environment.NewLine, casting.CastingFailureText);
        // The pass continued, so the same fact is a Warning row and the dock stays collapsed.
        var rows = dock.Groups.SelectMany(group => group.Rows).ToArray();
        ActivityRowViewModel warning = Assert.Single(rows, row => row.Kind == ActivityKind.Warning);
        Assert.Contains("could not be prepared", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Ryan.VoiceId, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, row => row.Kind == ActivityKind.Error);
        Assert.False(dock.IsExpanded);

        // The healed provider records the voice on the next pass, which clears the session mark.
        await casting.RefreshAsync();
        await casting.WaitForWarmupAsync();

        ryan = Row(casting, Ryan);
        Assert.False(ryan.HasPreviewFailure);
        Assert.DoesNotContain("Preview failed", ryan.DetailText);
    }

    [Fact]
    public async Task A_provider_failure_reports_the_provider_line_and_no_skipped_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("warmup-provider-line");
        ScriptedProvider provider = new(
            CatalogWithAccents((Aria, VoiceAccent.Us), (Ryan, VoiceAccent.Uk)),
            (_, _, _) => throw new TtsFailedException(
                "The Edge service is unreachable.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.ProviderUnavailable),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.StartupRefreshAsync();
        await casting.WaitForWarmupAsync();

        Assert.Contains("Preview warm-up stopped for edge", casting.CastingFailureText);
        Assert.DoesNotContain("skipped", casting.CastingFailureText, StringComparison.OrdinalIgnoreCase);
        Assert.All(casting.Rows, row => Assert.False(row.HasPreviewFailure));
    }

    [Fact]
    public async Task Opening_casting_after_a_refresh_where_every_provider_failed_warms_nothing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("failed-refresh-warmup");
        ScriptedProvider warm = Provider(Aria, Ryan);
        var provider = new SwitchingProvider(
            ScriptedProviderDescriptions.Edge,
            warm,
            new FailingCatalogProvider(),
            warm);
        BookWorkflow workflow = Workflow(Path.Combine(caseDirectory, "data"), provider);
        var casting = new CastingViewModel(
            workflow, new TtsProviderRegistry(provider), MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        await casting.StartupRefreshAsync();
        await casting.WaitForWarmupAsync();

        Assert.Equal(2, warm.Requests.Count);
        Assert.NotNull(workflow.ReadSnapshot().Catalog);
        string missing = Directory.GetFiles(ProviderFolder(workflow.DataRoot, "edge"))[0];
        File.Delete(missing);

        // A fresh import keeps the voice catalog, so the next read that fails for every provider
        // leaves the held catalog in place while naming no succeeded provider: nothing new is
        // eligible for warm-up, and opening Casting must not fall back to the earlier read.
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "startup.epub"));

        await casting.RefreshAsync();
        await casting.WaitForWarmupAsync();
        casting.NotifyCastingOpened();
        await casting.WaitForWarmupAsync();

        Assert.NotNull(workflow.ReadSnapshot().Catalog);
        Assert.Equal(2, warm.Requests.Count);
        Assert.False(File.Exists(missing));

        // The next read succeeds, so the newest read names the provider again, and an entry
        // deleted after that read comes back on the open trigger.
        await casting.RefreshAsync();
        await casting.WaitForWarmupAsync();
        Assert.Equal(3, warm.Requests.Count);
        Assert.True(File.Exists(missing));

        string other = Directory.GetFiles(ProviderFolder(workflow.DataRoot, "edge"))
            .Single(path => !string.Equals(path, missing, StringComparison.Ordinal));
        File.Delete(other);

        casting.NotifyCastingOpened();
        await casting.WaitForWarmupAsync();

        Assert.Equal(4, warm.Requests.Count);
        Assert.Equal(2, EntryFiles(workflow.DataRoot, "edge"));
    }

    [Fact]
    public async Task A_startup_read_that_cannot_run_starts_no_warmup_and_never_throws()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("startup-unavailable");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(
            dataRoot,
            () => "55555555-5555-5555-5555-555555555555",
            (_, _, _, _) => throw new InvalidOperationException("the preview slice never runs the analysis"),
            TtsProviderRegistry.Empty);
        var casting = new CastingViewModel(
            workflow, TtsProviderRegistry.Empty, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        // A registry that holds no provider refuses the read; the startup path keeps the screen
        // working and simply warms nothing, because there is no catalog to warm from.
        await casting.StartupRefreshAsync();
        await casting.WaitForWarmupAsync();

        Assert.False(casting.IsWarmingUp);
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static void MarshalInline(Action action) => action();

    private static CastingRowViewModel Row(CastingViewModel casting, VoiceReference voice) =>
        casting.Rows.Single(row => row.VoiceId == voice.VoiceId);

    /// <summary>
    /// An imported book with an editable cast, so the picker's rows are selectable and a refresh
    /// starts the warm-up the screen reports failures on.
    /// </summary>
    private static BookWorkflow ImportedWorkflow(string caseDirectory, ITtsProvider provider)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        BookWorkflow workflow = Workflow(dataRoot, provider);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "warmup.epub"));
        return workflow;
    }

    private static ScriptedProvider Provider(params VoiceReference[] voices) =>
        ProviderWithAccents([.. voices.Select(voice => (voice, VoiceAccent.Us))]);

    private static ScriptedProvider ProviderWithAccents(
        params (VoiceReference Voice, VoiceAccent Accent)[] voices) =>
        new(CatalogWithAccents(voices), ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10));

    private static TtsCatalogResult CatalogWithAccents(
        params (VoiceReference Voice, VoiceAccent Accent)[] voices) => new(
        [
            .. voices.Select(entry => new VoiceCatalogRecord(
                entry.Voice,
                BuiltIn: true,
                entry.Voice.VoiceId,
                Description: null,
                VoiceGender.Female,
                entry.Accent,
                SourceRevision: "fixture-catalog-1",
                Available: true,
                ProblemReason: null)),
        ],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static BookWorkflow Workflow(string dataRoot, ITtsProvider provider)
    {
        Directory.CreateDirectory(dataRoot);
        return BookWorkflowFixture.Open(
            dataRoot,
            () => "55555555-5555-5555-5555-555555555555",
            (_, _, _, _) => throw new InvalidOperationException("the preview slice never runs the analysis"),
            new TtsProviderRegistry(provider));
    }

    private static string ProviderFolder(string dataRoot, string providerId) =>
        new PreviewCache(dataRoot).ProviderDirectory(providerId);

    private static int EntryFiles(string dataRoot, string providerId)
    {
        string folder = ProviderFolder(dataRoot, providerId);
        return Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0;
    }

    /// <summary>
    /// Returns each step's catalog in order and keeps repeating the last one, so a test scripts a
    /// successful read, a failed one, and a successful one without polling call counts. Every
    /// synthesis goes to the first step, which is the one that writes the recording.
    /// </summary>
    private sealed class SwitchingProvider(TtsProviderDescription description, params ITtsProvider[] steps) : ITtsProvider
    {
        private int _step;

        public TtsProviderDescription Describe() => description;

        public TtsCatalogResult Catalog(CancellationToken cancellation) =>
            steps[Math.Min(_step++, steps.Length - 1)].Catalog(cancellation);

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation) =>
            steps[0].Synthesize(request, settings, cancellation);
    }
}
