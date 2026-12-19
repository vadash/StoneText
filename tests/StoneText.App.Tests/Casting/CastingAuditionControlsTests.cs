using StoneText.App.Analysis;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Analysis;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The audition controls over the casting screen: Play becomes Stop while one voice plays, another
/// selection stops the player and lands the assignment, a gated synthesis shows Preparing until
/// another selection cancels it, a failed synthesis marks its row until the next successful
/// preview, leaving Casting stops the player, and the role row carries the assignment mark and the
/// preference chip the selected-role strip shows.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class CastingAuditionControlsTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static readonly VoiceReference Aria = new(EdgeProvider.ProviderId, "en-US-AriaNeural");

    private static readonly VoiceReference Ryan = new(EdgeProvider.ProviderId, "en-GB-RyanNeural");

    private static void MarshalInline(Action action) => action();

    private static TtsCatalogResult Catalog() => new(
        [Record("en-US-AriaNeural", VoiceGender.Female), Record("en-GB-RyanNeural", VoiceGender.Male)],
        "fixture-catalog-1",
        DateTimeOffset.UnixEpoch);

    private static VoiceCatalogRecord Record(string voiceId, VoiceGender gender) => new(
        new VoiceReference(EdgeProvider.ProviderId, voiceId),
        BuiltIn: true,
        voiceId,
        Description: null,
        gender,
        VoiceAccent.Us,
        SourceRevision: "fixture-catalog-1",
        Available: true,
        ProblemReason: null);

    private static TtsSynthesisResult WriteReply(
        TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
        File.WriteAllBytes(request.DestinationPath, [1, 2, 3, 4]);
        return new TtsSynthesisResult(
            request.Voice, request.DestinationPath, ScriptedProviderDescriptions.Edge.NativeFormat, 0.1);
    }

    private static BookWorkflow ImportedWorkflow(string caseDirectory, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) => throw new InvalidOperationException("the audition slice never runs the analysis"),
            providers);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(caseDirectory, "audition.epub"));
        return workflow;
    }

    private static TtsProviderRegistry EdgeRegistry(
        Func<TtsSynthesisRequest, TtsSynthesisSettings, CancellationToken, TtsSynthesisResult> synthesize) =>
        new(new ScriptedProvider(Catalog(), synthesize, ScriptedProviderDescriptions.Edge));

    /// <summary>
    /// An imported book with the picker filled from the workflow's own catalog read: the fixed
    /// role rows exist and the cast is editable, so a voice is offered, selectable, and playable.
    /// </summary>
    private static (CastingViewModel Casting, BookWorkflow Workflow, ScriptedPreviewPlayer Player) NewScreen(
        string label, TtsProviderRegistry providers)
    {
        BookWorkflow workflow = ImportedWorkflow(WorkPaths.NewCaseDirectory(label), providers);
        var player = new ScriptedPreviewPlayer();
        var casting = TestViewModels.Casting(workflow, providers, MarshalInline, player, TestSettings.Document(workflow.DataRoot));
        // The read goes through the workflow so the picker starts filled and no background
        // warm-up pass owns the preview cache this test drives.
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();
        return (casting, workflow, player);
    }

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static CastRoleRowViewModel RoleRow(CastingViewModel casting, string characterId) =>
        casting.RoleRows.Single(row => row.Role.CharacterId == characterId);

    [Fact]
    public async Task Playing_a_voice_turns_its_play_control_into_stop_and_a_second_press_stops_it()
    {
        (CastingViewModel casting, _, ScriptedPreviewPlayer player) =
            NewScreen("audition-controls-play", EdgeRegistry(WriteReply));
        CastingRowViewModel aria = Row(casting, Aria.VoiceId);

        Assert.Equal("Play", aria.PlayLabel);
        Assert.True(aria.PlayCommand.CanExecute(null));

        await casting.TogglePreviewAsync(aria);

        Assert.Equal(Aria, casting.PlayingVoice);
        Assert.True(aria.IsPlaying);
        Assert.Equal("Stop", aria.PlayLabel);
        // Stop stays enabled while this voice plays; the same control reaches the stop path.
        Assert.True(aria.PlayCommand.CanExecute(null));
        int closes = player.CloseCount;

        await casting.TogglePreviewAsync(aria);

        Assert.Null(casting.PlayingVoice);
        Assert.False(aria.IsPlaying);
        Assert.Equal("Play", aria.PlayLabel);
        Assert.Equal(closes + 1, player.CloseCount);
    }

    [Fact]
    public async Task Another_voice_selection_stops_playback_and_lands_the_assignment()
    {
        (CastingViewModel casting, BookWorkflow workflow, ScriptedPreviewPlayer player) =
            NewScreen("audition-controls-switch", EdgeRegistry(WriteReply));
        await casting.TogglePreviewAsync(Row(casting, Aria.VoiceId));
        Assert.Equal(Aria, casting.PlayingVoice);
        CastingRowViewModel ryan = Row(casting, Ryan.VoiceId);
        int closes = player.CloseCount;

        casting.SelectedRow = ryan;

        Assert.Null(casting.PlayingVoice);
        Assert.Equal(closes + 1, player.CloseCount);
        Assert.True(ryan.IsCurrentChoice);
        Assert.Equal(
            new CastAssignment(Ryan, VoiceProvenance.Manual),
            workflow.ReadSnapshot().Cast.StateOf(workflow.ReadSnapshot().Cast.Roles[0])?.Assignment);
    }

    [Fact]
    public async Task A_gated_synthesis_shows_preparing_and_another_selection_cancels_it()
    {
        var provider = new GatedProvider();
        var providers = new TtsProviderRegistry(provider);
        (CastingViewModel casting, _, _) = NewScreen("audition-controls-preparing", providers);
        CastingRowViewModel aria = Row(casting, Aria.VoiceId);
        CastingRowViewModel ryan = Row(casting, Ryan.VoiceId);

        Task play = casting.TogglePreviewAsync(aria);
        await provider.Entered.WaitAsync(Wait);

        Assert.Equal(Aria, casting.PreparingVoice);
        Assert.True(aria.IsPreparing);
        Assert.Equal("Preparing", aria.PlayLabel);
        // Play stays disabled while this voice is being recorded.
        Assert.False(aria.PlayCommand.CanExecute(null));

        casting.SelectedRow = ryan;

        Assert.Null(casting.PreparingVoice);
        await provider.Cancelled.WaitAsync(Wait);
        await play.WaitAsync(Wait);
        Assert.Null(casting.PlayingVoice);
        Assert.True(ryan.IsCurrentChoice);

        // The row that was preparing plays once the cancel is done, and its control offers Stop.
        await casting.TogglePreviewAsync(aria);

        Assert.True(aria.IsPlaying);
        Assert.Equal("Stop", aria.PlayLabel);
        Assert.True(aria.PlayCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_user_preview_failure_marks_the_row_and_a_later_success_clears_it()
    {
        int attempts = 0;
        string reason = "The service rejected the request.";
        (CastingViewModel casting, _, _) = NewScreen(
            "audition-controls-failure-mark",
            EdgeRegistry((request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    throw new TtsFailedException(
                        reason, TtsFailureKind.WorkerReported, TtsFailureCategory.InvalidRequest);
                }
                return WriteReply(request, settings, cancellation);
            }));
        CastingRowViewModel aria = Row(casting, Aria.VoiceId);

        await casting.TogglePreviewAsync(aria);

        Assert.True(aria.HasPreviewFailure);
        // The event's reason reaches the row unchanged; nothing is parsed out of the failure line.
        Assert.Equal($"Preview failed: {reason}", aria.PreviewFailureText);
        Assert.Contains($"Preview failed: {reason}", aria.DetailText);
        Assert.Contains($"Preview failed: {reason}", aria.ToolTipText!);
        Assert.True(aria.IsSelectable);
        Assert.True(casting.HasCastingFailure);

        // The next successful recording reaches Playing, which spends the mark.
        await casting.TogglePreviewAsync(aria);

        Assert.Equal(Aria, casting.PlayingVoice);
        Assert.False(aria.HasPreviewFailure);
        Assert.DoesNotContain("Preview failed", aria.DetailText);
        Assert.Null(aria.ToolTipText);
    }

    [Fact]
    public async Task Leaving_casting_stops_the_player()
    {
        (CastingViewModel casting, _, ScriptedPreviewPlayer player) =
            NewScreen("audition-controls-closed", EdgeRegistry(WriteReply));
        await casting.TogglePreviewAsync(Row(casting, Aria.VoiceId));
        Assert.Equal(Aria, casting.PlayingVoice);
        int closes = player.CloseCount;

        casting.NotifyCastingClosed();

        Assert.Null(casting.PlayingVoice);
        Assert.Equal(closes + 1, player.CloseCount);
    }

    [Fact]
    public async Task The_role_row_carries_the_assignment_mark_and_the_preference_chip()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("audition-controls-strip");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Analyzed(
            AnalysisFixtures.MergeEpub(caseDirectory, "strip.epub"),
            (job, cancellation, progress, _) =>
                AnalysisFixtures.FixtureAnalyze("booknlp_output_merge", job, cancellation, progress),
            dataRoot,
            () => Guid.NewGuid().ToString("D"),
            TtsProviderRegistry.Empty);
        var casting = TestViewModels.Casting(
            workflow, TtsProviderRegistry.Empty, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));

        Assert.True(casting.HasSelectedRole);
        CastRoleRowViewModel tom = RoleRow(casting, "3");
        Assert.False(tom.HasAssignmentMark);
        Assert.Equal("Male · from pronouns", tom.PreferenceChipText);

        workflow.ForceAssignment(tom.Role, Aria);
        casting.RefreshRoles();
        tom = RoleRow(casting, "3");

        Assert.True(tom.HasAssignmentMark);
        Assert.Equal("yours", tom.ProvenanceText);

        tom.Preference = CastingPreference.Female;

        Assert.Equal("Female · yours", tom.PreferenceChipText);

        tom.ShowPreference(CastingPreference.Unrestricted, PreferenceSource.None);

        Assert.Equal("Unrestricted", tom.PreferenceChipText);

        casting.SelectedRoleRow = null;

        Assert.False(casting.HasSelectedRole);
    }

    /// <summary>
    /// A provider whose first synthesis waits until the audition cancels it, so Preparing is
    /// observable and the cancellation the stop path performs is observable too. Every later
    /// synthesis answers at once, so the row that was preparing can play afterwards.
    /// </summary>
    private sealed class GatedProvider : ITtsProvider
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _syntheses;

        public Task Entered => _entered.Task;

        public Task Cancelled => _cancelled.Task;

        public TtsProviderDescription Describe() => ScriptedProviderDescriptions.Edge;

        public TtsCatalogResult Catalog(CancellationToken cancellation) => CastingAuditionControlsTests.Catalog();

        public TtsSynthesisResult Synthesize(
            TtsSynthesisRequest request, TtsSynthesisSettings settings, CancellationToken cancellation)
        {
            if (Interlocked.Increment(ref _syntheses) > 1)
                return WriteReply(request, settings, cancellation);
            _entered.TrySetResult();
            try
            {
                Task.Delay(Timeout.Infinite, cancellation).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                _cancelled.TrySetResult();
                throw;
            }
            cancellation.ThrowIfCancellationRequested();
            return WriteReply(request, settings, cancellation);
        }
    }
}
