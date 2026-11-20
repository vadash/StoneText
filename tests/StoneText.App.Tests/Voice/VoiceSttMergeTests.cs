using StoneText.App.Audio;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The merged voice source at its FFmpeg seam: dropped files join in drop order with one 300 ms
/// digital-silence seam between neighbours and none at either edge, every input is normalized to
/// the same 24 kHz mono PCM before the concat demuxer reads it, and the pool owns the temporary
/// folder until it is disposed.
/// </summary>
public sealed class VoiceSttMergeTests
{
    [Fact]
    public void Two_sources_join_in_drop_order_with_one_300_ms_seam_between_them()
    {
        string area = WorkPaths.NewCaseDirectory("voice-stt-merge");
        (string first, string second) = Sources(area);
        var runner = new RecordingRunner();
        var merger = new BundledVoiceSourceMerger(Tools(area), runner.Run);

        VoiceSourcePool pool = merger.Merge([first, second], CancellationToken.None);

        Assert.Equal([first, second], pool.SourcePaths);
        Assert.Equal("merged.wav", Path.GetFileName(pool.MergedPath));
        Assert.True(File.Exists(pool.MergedPath));
        string list = Path.Combine(Path.GetDirectoryName(pool.MergedPath)!, "concat.txt");
        Assert.Equal(
            ["ffconcat version 1.0", "file '0000.wav'", "file 'silence.wav'", "file '0001.wav'"],
            File.ReadAllLines(list));

        var normalizes = runner.Calls.Where(call => !call.Arguments.Contains("lavfi")
            && !call.Arguments.Contains("concat")).ToList();
        Assert.Equal(2, normalizes.Count);
        Assert.Equal(first, normalizes[0].Arguments[ValueAfter(normalizes[0].Arguments, "-i")]);
        Assert.Equal(second, normalizes[1].Arguments[ValueAfter(normalizes[1].Arguments, "-i")]);
        foreach (var call in normalizes)
        {
            Assert.Equal("24000", call.Arguments[ValueAfter(call.Arguments, "-ar")]);
            Assert.Equal("1", call.Arguments[ValueAfter(call.Arguments, "-ac")]);
            Assert.Equal("pcm_s16le", call.Arguments[ValueAfter(call.Arguments, "-c:a")]);
        }

        var silence = Assert.Single(runner.Calls, call => call.Arguments.Contains("lavfi"));
        Assert.Contains("0.300", silence.Arguments);
        Assert.Contains("anullsrc=r=24000:cl=mono", silence.Arguments);

        pool.Dispose();
    }

    [Fact]
    public void One_source_needs_no_seam_and_still_comes_back_as_one_merged_wav()
    {
        string area = WorkPaths.NewCaseDirectory("voice-stt-merge-single");
        (string first, _) = Sources(area);
        var runner = new RecordingRunner();
        var merger = new BundledVoiceSourceMerger(Tools(area), runner.Run);

        VoiceSourcePool pool = merger.Merge([first], CancellationToken.None);

        Assert.Equal(["ffconcat version 1.0", "file '0000.wav'"], File.ReadAllLines(
            Path.Combine(Path.GetDirectoryName(pool.MergedPath)!, "concat.txt")));
        Assert.DoesNotContain(runner.Calls, call => call.Arguments.Contains("lavfi"));
        pool.Dispose();
    }

    [Fact]
    public void A_missing_source_is_a_named_failure_before_any_tool_runs()
    {
        string area = WorkPaths.NewCaseDirectory("voice-stt-merge-missing");
        string missing = Path.Combine(area, "missing.wav");
        var runner = new RecordingRunner();
        var merger = new BundledVoiceSourceMerger(Tools(area), runner.Run);

        VoiceMergeException failure = Assert.Throws<VoiceMergeException>(() =>
        {
            merger.Merge([missing], CancellationToken.None);
        });

        Assert.Contains(missing, failure.Message, StringComparison.Ordinal);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Disposing_the_pool_discards_the_temporary_folder()
    {
        string area = WorkPaths.NewCaseDirectory("voice-stt-merge-dispose");
        (string first, _) = Sources(area);
        var merger = new BundledVoiceSourceMerger(Tools(area), new RecordingRunner().Run);
        VoiceSourcePool pool = merger.Merge([first], CancellationToken.None);
        string folder = Path.GetDirectoryName(pool.MergedPath)!;
        Assert.True(Directory.Exists(folder));

        pool.Dispose();

        Assert.False(Directory.Exists(folder));
    }

    private static (string First, string Second) Sources(string area)
    {
        string first = Path.Combine(area, "first.wav");
        string second = Path.Combine(area, "second.wav");
        File.WriteAllText(first, "first audio");
        File.WriteAllText(second, "second audio");
        return (first, second);
    }

    private static int ValueAfter(IReadOnlyList<string> arguments, string option)
    {
        int index = arguments.ToList().IndexOf(option);
        Assert.True(index >= 0 && index + 1 < arguments.Count, $"the arguments hold no {option} value");
        return index + 1;
    }

    private static FfmpegTools Tools(string area)
    {
        string ffmpeg = Path.Combine(area, "ffmpeg.exe");
        string ffprobe = Path.Combine(area, "ffprobe.exe");
        File.WriteAllBytes(ffmpeg, [9]);
        File.WriteAllBytes(ffprobe, [9]);
        return new FfmpegTools(ffmpeg, ffprobe);
    }

    private sealed class RecordingRunner
    {
        public List<(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory)> Calls { get; } = [];

        public ToolRunResult Run(
            string executable,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan deadline,
            CancellationToken cancellation)
        {
            Calls.Add((executable, arguments.ToList(), workingDirectory));
            string target = arguments[^1];
            string path = Path.IsPathRooted(target) ? target : Path.Combine(workingDirectory, target);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fake ffmpeg output");
            return new ToolRunResult(0, "", "");
        }
    }
}
