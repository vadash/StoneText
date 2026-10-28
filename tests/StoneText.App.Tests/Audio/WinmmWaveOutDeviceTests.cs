using System.Runtime.InteropServices;
using StoneText.App.Audio;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The production playback artifact: the real <see cref="WinmmWaveOutDevice"/> driven by
/// <see cref="WaveOutPreviewPlayer"/> over the bundled FFmpeg and a real preview file. The test
/// proves the whole path end to end, that the device is released so the caller can delete the
/// file, and that a machine without a render device reports that as user text instead of failing
/// another way. Either branch is deterministic, so nothing here is skipped.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class WinmmWaveOutDeviceTests
{
    private static readonly TimeSpan SettleDeadline = TimeSpan.FromSeconds(20);

    [Fact]
    public void A_real_preview_plays_through_the_real_device_and_releases_the_file()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("preview-play");
        string preview = Path.Combine(caseDirectory, "preview.wav");
        File.Copy(FfmpegFixture.FixtureWav, preview);
        int devices = RenderDeviceCount();

        var player = new WaveOutPreviewPlayer(
            () => new BundledPreviewAudioDecoder(FfmpegFixture.Tools),
            () => new WinmmWaveOutDevice());
        var failures = new List<string>();
        using var gate = new ManualResetEventSlim(false);
        player.OpenFailed += message =>
        {
            lock (failures)
                failures.Add(message);
            gate.Set();
        };

        player.Open(preview);
        player.Play();
        if (devices == 0)
            Assert.True(gate.Wait(SettleDeadline), "A machine without a render device never reported the failure.");
        else
            Assert.False(gate.Wait(TimeSpan.FromMilliseconds(1500)), "A working render device reported a failure.");

        player.Close();

        lock (failures)
        {
            if (devices == 0)
            {
                string message = Assert.Single(failures);
                Assert.StartsWith("The audio device could not play the preview: ", message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Empty(failures);
            }
        }
        File.Delete(preview);
        Assert.False(File.Exists(preview));
    }

    /// <summary>
    /// Asked of winmm directly, so the production type carries no member that only a test reads:
    /// zero devices makes the failure branch the expected one, not a reason to skip.
    /// </summary>
    private static int RenderDeviceCount() => (int)waveOutGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern uint waveOutGetNumDevs();
}
