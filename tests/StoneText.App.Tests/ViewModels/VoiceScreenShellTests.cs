using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.ViewModels;

/// <summary>
/// The Voice rail entry and empty screen at the view-model seam: the rail reaches it as an
/// unnumbered screen beside Settings, moving to and from it leaves the live book and its lock
/// state untouched, and it reports an empty state before any ingress.
/// </summary>
public sealed class VoiceScreenShellTests
{
    private static readonly Action<Action> MarshalInline = action => action();

    private static string NewDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static MainWindowViewModel Model(BookWorkflow workflow) => new(
        workflow,
        TtsProviderRegistry.Empty,
        MarshalInline,
        TestSettings.For(workflow.DataRoot),
        new ScriptedPreviewPlayer(),
        TestSettings.Document(workflow.DataRoot));

    [Fact]
    public void Rail_moves_to_voice_and_back_like_the_other_unnumbered_entry()
    {
        var model = Model(BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("voice-shell-rail"))));

        Assert.True(model.ShowVoiceCommand.CanExecute(null));

        model.ShowVoiceCommand.Execute(null);

        Assert.Equal(AppScreen.Voice, model.ActiveScreen);
        Assert.True(model.IsVoiceActive);
        Assert.False(model.IsBookActive);
        Assert.False(model.IsReviewActive);
        Assert.False(model.IsCastingActive);
        Assert.False(model.IsConversionActive);
        Assert.False(model.IsSettingsActive);

        model.ShowBookCommand.Execute(null);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.IsBookActive);
        Assert.False(model.IsVoiceActive);

        model.ShowSettingsCommand.Execute(null);
        model.ShowVoiceCommand.Execute(null);

        Assert.Equal(AppScreen.Voice, model.ActiveScreen);
        Assert.True(model.IsVoiceActive);
        Assert.False(model.IsSettingsActive);
    }

    [Fact]
    public async Task Moving_to_and_from_voice_leaves_the_live_book_and_its_lock_untouched()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("voice-shell-lock"), commits: 1);
        var model = Model(ready.Workflow);
        string? conversionId = ready.Workflow.ReadSnapshot().Import?.ConversionId;
        int chapters = ready.Workflow.ReadSnapshot().Chapters.Count;
        Assert.True(model.HasBookLock);

        Assert.True(model.ShowVoiceCommand.CanExecute(null));
        model.ShowVoiceCommand.Execute(null);

        Assert.Equal(AppScreen.Voice, model.ActiveScreen);
        Assert.True(model.IsVoiceActive);
        Assert.True(model.HasBookLock);
        Assert.Equal(conversionId, ready.Workflow.ReadSnapshot().Import?.ConversionId);
        Assert.Equal(chapters, ready.Workflow.ReadSnapshot().Chapters.Count);

        model.ShowBookCommand.Execute(null);

        Assert.Equal(AppScreen.Book, model.ActiveScreen);
        Assert.True(model.HasBookLock);
        Assert.Equal(conversionId, ready.Workflow.ReadSnapshot().Import?.ConversionId);
        Assert.Equal(chapters, ready.Workflow.ReadSnapshot().Chapters.Count);
    }

    [Fact]
    public void Voice_shows_an_empty_state_before_any_ingress()
    {
        var model = Model(BookWorkflowFixture.Open(NewDataRoot(WorkPaths.NewCaseDirectory("voice-shell-empty"))));

        Assert.False(model.Voice.HasVoiceSource);
    }
}
