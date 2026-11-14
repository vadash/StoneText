using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// The casting screen's one live region: a readiness change speaks the current readiness sentence
/// once, a preview miss speaks Preparing then ready for that voice, a later cached hit for the same
/// voice speaks ready again because it is a new event, and a stop or an unchanged state speaks
/// nothing.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class LiveRegionTests
{
    private static readonly VoiceReference Aria = new(EdgeProvider.ProviderId, "en-US-AriaNeural");

    private static void MarshalInline(Action action) => action();

    private static TtsCatalogResult Catalog() => new(
        [Record("en-US-AriaNeural", VoiceGender.Female)],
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

    private static TtsProviderRegistry EdgeRegistry() =>
        new(new ScriptedProvider(Catalog(), WriteReply, ScriptedProviderDescriptions.Edge));

    /// <summary>
    /// An imported book with the picker filled from the workflow's own catalog read, so a voice is
    /// offered and playable. The read goes through the workflow so no background warm-up pass owns
    /// the preview cache this test drives.
    /// </summary>
    private static (CastingViewModel Casting, BookWorkflow Workflow) NewScreen(
        string label, TtsProviderRegistry providers)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory(label), "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(
            dataRoot, () => Guid.NewGuid().ToString("D"),
            (_, _, _, _) => throw new InvalidOperationException("the live region slice never runs the analysis"),
            providers);
        workflow.Import(EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Tom said, \"Hello there.\"")
            .Build(Path.GetDirectoryName(dataRoot)!, "live-region.epub"));
        var casting = new CastingViewModel(workflow, providers, MarshalInline, new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot));
        workflow.RefreshCatalog(CancellationToken.None);
        casting.RefreshRoles();
        return (casting, workflow);
    }

    private static CastingRowViewModel Row(CastingViewModel casting, string voiceId) =>
        casting.Rows.Single(row => row.VoiceId == voiceId);

    private static CastRole Narrator(CastingViewModel casting) =>
        casting.RoleRows.Single(row => row.Role.Kind == CastRoleKind.Narrator).Role;

    private static List<string> Listen(CastingViewModel casting)
    {
        var announcements = new List<string>();
        casting.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CastingViewModel.LiveAnnouncementText))
                announcements.Add(casting.LiveAnnouncementText);
        };
        return announcements;
    }

    [Fact]
    public void A_readiness_change_is_announced_once_and_an_unchanged_read_is_silent()
    {
        TtsProviderRegistry providers = EdgeRegistry();
        (CastingViewModel casting, BookWorkflow workflow) = NewScreen("live-region-readiness", providers);
        List<string> announcements = Listen(casting);
        string before = casting.ReadinessText;

        workflow.ForceAssignment(Narrator(casting), Aria);
        casting.RefreshRoles();

        string after = casting.ReadinessText;
        Assert.NotEqual(before, after);
        Assert.Equal(new[] { after }, announcements);

        casting.RefreshRoles();

        Assert.Equal(new[] { after }, announcements);
    }

    [Fact]
    public async Task A_miss_then_a_stop_then_the_same_voice_as_a_hit_announces_ready_twice()
    {
        TtsProviderRegistry providers = EdgeRegistry();
        (CastingViewModel casting, _) = NewScreen("live-region-repeat", providers);
        List<string> announcements = Listen(casting);

        // The first press misses: the voice synthesizes, so Preparing precedes ready.
        await casting.TogglePreviewAsync(Row(casting, Aria.VoiceId));

        Assert.Equal(
            new[]
            {
                $"Preparing voice {Aria.VoiceId}.",
                $"Voice ready: {Aria.VoiceId}.",
            },
            announcements);

        // The second press stops the playing preview, which has no state left to speak.
        await casting.TogglePreviewAsync(Row(casting, Aria.VoiceId));
        Assert.Equal(2, announcements.Count);

        // The third press hits the recording that stop retained, so ready speaks again without
        // Preparing: it is a new event even though the sentence is the one already published.
        await casting.TogglePreviewAsync(Row(casting, Aria.VoiceId));

        Assert.Equal(
            new[]
            {
                $"Preparing voice {Aria.VoiceId}.",
                $"Voice ready: {Aria.VoiceId}.",
                $"Voice ready: {Aria.VoiceId}.",
            },
            announcements);
    }

    [Fact]
    public async Task A_stop_and_an_unchanged_state_notification_announce_nothing()
    {
        TtsProviderRegistry providers = EdgeRegistry();
        (CastingViewModel casting, _) = NewScreen("live-region-silent", providers);
        List<string> announcements = Listen(casting);
        await casting.TogglePreviewAsync(Row(casting, Aria.VoiceId));
        Assert.Equal(2, announcements.Count);

        // The press stops the playing preview. The audition also raises its state again while both
        // voices stay null, and neither cleared state speaks.
        await casting.TogglePreviewAsync(Row(casting, Aria.VoiceId));
        casting.StopPreview();

        Assert.Equal(2, announcements.Count);
    }
}
