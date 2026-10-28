using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// ptts reports every failure as one line of stderr and a non-zero exit. The only distinction it
/// makes reliably is whether that line names a path: a path means the voice asset could not be
/// read, which is a voice problem the casting UI can act on. Everything else is a synthesis
/// failure. A clean exit that left no audio is a local output failure, checked before the exit
/// code so a missing destination never reads as success. Cancellation is not a failure and the
/// classifier never sees it.
/// </summary>
public sealed class PhononFailureMappingTests
{
    public static TheoryData<int, string, bool, TtsFailureCategory> Failures => new()
    {
        // A missing voice asset: ptts names the .safetensors path it could not open.
        {
            1,
            "Error: path: \"C:\\runtime\\phonon\\voices\\ghost.safetensors\" The system cannot find the file specified. (os error 2)",
            false,
            TtsFailureCategory.VoiceUnusable
        },
        // The same failure reached over a UNC path still names a path.
        {
            1,
            "Error: could not read \\\\srv\\share\\voices/x.safetensors: access denied",
            false,
            TtsFailureCategory.VoiceUnusable
        },
        // A bare drive path with no "path:" prefix is still a path.
        { 1, "Error: no checkpoint at \"C:\\x\\model\"", false, TtsFailureCategory.VoiceUnusable },
        // The unknown-voice rejection names no path at all, so it is a synthesis failure.
        {
            1,
            "Error: no voice 'nope': the model has default, and --list-voices lists the catalog's",
            false,
            TtsFailureCategory.Synthesis
        },
        // Any other non-zero exit is a synthesis failure, including one that wrote partial audio.
        { 3, "Error: sampling failed", false, TtsFailureCategory.Synthesis },
        { 1, "", true, TtsFailureCategory.Synthesis },
        // A clean exit that left no file is a local output failure.
        { 0, "", false, TtsFailureCategory.LocalOutput },
        // A clean exit that left a zero-length file is the same failure: the child owed audio.
        { 0, "", true, TtsFailureCategory.LocalOutput },
    };

    // The child never classifies a success: a clean exit with a non-empty file returns first, so
    // this helper only ever sees a run that already failed.
    [Theory]
    [MemberData(nameof(Failures))]
    public void The_exit_code_and_stderr_choose_the_category(
        int exitCode, string standardError, bool producedOutput, TtsFailureCategory expected)
    {
        Assert.Equal(expected, PhononFailure.Classify(exitCode, standardError, producedOutput));
    }

    [Fact]
    public void The_deadline_message_names_the_budget_and_the_voice()
    {
        var options = new PhononProviderOptions
        {
            RuntimeDirectory = @"C:\runtime\phonon",
            LaunchPlan = ChildLaunchPlan.ForSynthesis(ProcessorTopology.Read(), 2),
            Deadline = TimeSpan.FromMinutes(10),
        };

        string message = PhononFailure.DeadlineMessage(options, "abc123");

        Assert.Contains("10", message, StringComparison.Ordinal);
        Assert.Contains("abc123", message, StringComparison.Ordinal);
        Assert.Contains("ptts.exe", message, StringComparison.Ordinal);
    }
}
