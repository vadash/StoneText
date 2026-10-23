using System.Diagnostics;
using System.Windows.Threading;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Casting;

/// <summary>
/// A12 proof without any Phonon code: the committed 24 kHz mono 16-bit PCM WAV fixture opens and
/// plays through the real WPF MediaPlayer (MediaOpened, positive duration), Close releases the
/// file, and the delete of an adjacent temp copy then succeeds. The fixture is copied to a temp
/// path first so the proof exercises exactly the release-then-delete order the preview uses.
/// </summary>
public sealed class PreviewPlayerWavTests
{
    [Fact]
    public void MediaPlayer_opens_plays_and_releases_the_bundled_wav()
    {
        string wavFixture = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "audio", "preview-fixture.wav");
        Assert.True(File.Exists(wavFixture), $"the committed WAV fixture is missing: {wavFixture}");
        string caseDirectory = WorkPaths.NewCaseDirectory("wav-playback");
        string tempCopy = Path.Combine(caseDirectory, "preview.wav");
        File.Copy(wavFixture, tempCopy);

        var settled = new ManualResetEventSlim(false);
        Exception? failure = null;
        double? durationSeconds = null;
        bool mediaOpened = false;

        var thread = new Thread(() =>
        {
            try
            {
                // MediaPlayer binds events to the Dispatcher of its creating thread, so the wait
                // pumps that Dispatcher until the media settles instead of blocking it.
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                var player = new System.Windows.Media.MediaPlayer();
                var opened = new ManualResetEventSlim(false);
                var failed = new ManualResetEventSlim(false);
                string? failMessage = null;
                player.MediaOpened += (_, _) => opened.Set();
                player.MediaFailed += (_, e) =>
                {
                    failMessage = e.ErrorException.Message;
                    failed.Set();
                };

                player.Open(new Uri(tempCopy));
                player.Play();

                var frame = new DispatcherFrame();
                var stopwatch = Stopwatch.StartNew();
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
                timer.Tick += (_, _) =>
                {
                    if (opened.IsSet || failed.IsSet || stopwatch.Elapsed > TimeSpan.FromSeconds(30))
                    {
                        timer.Stop();
                        frame.Continue = false;
                    }
                };
                timer.Start();
                Dispatcher.PushFrame(frame);

                if (failed.IsSet)
                    throw new InvalidOperationException($"MediaPlayer reported MediaFailed for the WAV fixture: {failMessage}");
                mediaOpened = opened.IsSet;
                Assert.True(mediaOpened, "MediaPlayer never raised MediaOpened for the WAV fixture.");
                durationSeconds = player.NaturalDuration.HasTimeSpan
                    ? player.NaturalDuration.TimeSpan.TotalSeconds
                    : 0;
                Assert.True(durationSeconds > 0, $"the WAV fixture reported a non-positive duration: {durationSeconds}");

                // Close releases the file BEFORE the temp copy is deleted, and the deletion succeeds.
                player.Close();
                File.Delete(tempCopy);
                Assert.False(File.Exists(tempCopy));
            }
            catch (Exception unexpected)
            {
                failure = unexpected;
            }
            finally
            {
                settled.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(settled.Wait(TimeSpan.FromSeconds(60)), "the WAV playback proof did not settle in time.");
        if (failure is not null)
            throw failure;
        Assert.True(mediaOpened);
        Assert.True(durationSeconds > 0);
    }
}
