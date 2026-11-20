using System.Diagnostics;
using System.Text.Json;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// The worker's word-to-speaker merge at its pure seam: a canned transcript and a canned
/// diarization run through the production module without loading either model. A word takes the
/// turn it overlaps most, and a word between turns takes the nearest turn; words stay ordered and
/// keep their text.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class SttMergeTests
{
    [Fact]
    public void Merge_gives_each_word_the_turn_it_overlaps_most()
    {
        IReadOnlyList<MergedWord> merged = RunMergeProbe("""
            {
              "words": [
                { "text": "Alpha,", "start": 0.0, "end": 0.5 },
                { "text": "beta.", "start": 0.5, "end": 0.95 },
                { "text": "Gamma,", "start": 2.0, "end": 2.4 },
                { "text": "delta.", "start": 2.4, "end": 2.9 }
              ],
              "turns": [
                { "start": 0.0, "end": 1.0, "speaker": "SPEAKER_00" },
                { "start": 1.8, "end": 3.2, "speaker": "SPEAKER_01" }
              ]
            }
            """);

        Assert.Equal(
            ["Alpha,", "beta.", "Gamma,", "delta."],
            merged.Select(word => word.Text));
        Assert.Equal(
            ["SPEAKER_00", "SPEAKER_00", "SPEAKER_01", "SPEAKER_01"],
            merged.Select(word => word.Speaker));
        Assert.Equal(0.0, merged[0].Start);
        Assert.Equal(2.9, merged[^1].End);
    }

    [Fact]
    public void Merge_gives_a_word_between_turns_the_nearest_turn()
    {
        IReadOnlyList<MergedWord> merged = RunMergeProbe("""
            {
              "words": [
                { "text": "Between", "start": 1.5, "end": 1.55 }
              ],
              "turns": [
                { "start": 0.0, "end": 1.0, "speaker": "SPEAKER_00" },
                { "start": 1.6, "end": 2.0, "speaker": "SPEAKER_01" }
              ]
            }
            """);

        Assert.Equal("SPEAKER_01", Assert.Single(merged).Speaker);
    }

    private sealed record MergedWord(string Text, double Start, double End, string Speaker);

    private static List<MergedWord> RunMergeProbe(string fixtureJson)
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("stt-merge-probe");
        string fixture = Path.Combine(caseDirectory, "fixture.json");
        File.WriteAllText(fixture, fixtureJson);
        string worker = Path.Combine(WorkPaths.RepoRoot, "workers", "stt", "worker.py");
        var start = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = caseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-X");
        start.ArgumentList.Add("utf8");
        start.ArgumentList.Add(Path.Combine(scripts, "stt_merge_probe.py"));
        start.ArgumentList.Add(worker);
        start.ArgumentList.Add(fixture);

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The STT merge probe did not finish within 60 s.");
        }
        string output = stdout.GetAwaiter().GetResult();
        string error = stderr.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, $"The STT merge probe failed: {error}");

        using JsonDocument document = JsonDocument.Parse(output);
        return document.RootElement.EnumerateArray().Select(word => new MergedWord(
            word.GetProperty("text").GetString()!,
            word.GetProperty("start").GetDouble(),
            word.GetProperty("end").GetDouble(),
            word.GetProperty("speaker").GetString()!)).ToList();
    }
}
