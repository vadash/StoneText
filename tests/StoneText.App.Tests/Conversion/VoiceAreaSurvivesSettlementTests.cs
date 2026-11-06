using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The voice area survives conversion settlement at the workflow seam: discarding an unfinished
/// conversion and cleaning up a completed one remove only the owned work tree while the sibling
/// voices area stays byte-identical. The cleanup code is untouched; this test only proves it.
/// </summary>
public sealed class VoiceAreaSurvivesSettlementTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static ScriptedProvider Scripted() =>
        new(ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));

    private static string SeedVoiceArea(string dataRoot)
    {
        string package = Path.Combine(dataRoot, "voices", "omnivoice", "my-voice", "voice.json");
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        File.WriteAllText(package, """{"schema_version":1}""");
        return package;
    }

    [Fact]
    public async Task A_discard_keeps_the_voice_area()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-area-discard");
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(caseDirectory, commits: 2);
        string package = SeedVoiceArea(ready.DataRoot);
        string hash = ConversionTestSupport.Sha256OfFile(package);

        BookWorkflow reopened = ReadyWorkflow.Open(ready.DataRoot, RecoveryTestSupport.IdleProvider());
        reopened.DiscardUnfinishedConversion();

        Assert.False(Directory.Exists(ready.Tree.Root));
        Assert.True(File.Exists(package));
        Assert.Equal(hash, ConversionTestSupport.Sha256OfFile(package));
    }

    [Fact]
    public async Task A_completed_conversions_cleanup_keeps_the_voice_area()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("voice-area-cleanup");
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted());
        string package = SeedVoiceArea(ready.DataRoot);
        string hash = ConversionTestSupport.Sha256OfFile(package);
        string workRoot = ready.Tree.Root;

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(workRoot));
        Assert.True(File.Exists(package));
        Assert.Equal(hash, ConversionTestSupport.Sha256OfFile(package));
    }
}
