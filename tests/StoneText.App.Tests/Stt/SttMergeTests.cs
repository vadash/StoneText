using System.Diagnostics;
using System.Text.Json;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// The worker's word-to-speaker merge and word ordering at their pure seams: canned transcripts
/// and diarizations run through the production module without loading either model. A word
/// takes the turn it overlaps most, else the nearest turn, with ties to the earlier sorted turn.
/// Merge keeps input order and text; ordering sorts validated words by start then end.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class SttMergeTests
{
    public static TheoryData<string, string[], string[], double, double> MergeCases => new()
    {
        {
            """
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
            """,
            ["Alpha,", "beta.", "Gamma,", "delta."],
            ["SPEAKER_00", "SPEAKER_00", "SPEAKER_01", "SPEAKER_01"],
            0.0,
            2.9
        },
        {
            """
            {
              "words": [
                { "text": "Between", "start": 1.5, "end": 1.55 }
              ],
              "turns": [
                { "start": 0.0, "end": 1.0, "speaker": "SPEAKER_00" },
                { "start": 1.6, "end": 2.0, "speaker": "SPEAKER_01" }
              ]
            }
            """,
            ["Between"],
            ["SPEAKER_01"],
            1.5,
            1.55
        },
        {
            """
            {
              "words": [
                { "text": "TiedOverlap", "start": 0.5, "end": 1.5 }
              ],
              "turns": [
                { "start": 0.0, "end": 1.0, "speaker": "SPEAKER_00" },
                { "start": 1.0, "end": 2.0, "speaker": "SPEAKER_01" }
              ]
            }
            """,
            ["TiedOverlap"],
            ["SPEAKER_00"],
            0.5,
            1.5
        },
        {
            """
            {
              "words": [
                { "text": "TiedGap", "start": 1.5, "end": 2.5 }
              ],
              "turns": [
                { "start": 0.0, "end": 1.0, "speaker": "SPEAKER_00" },
                { "start": 3.0, "end": 4.0, "speaker": "SPEAKER_01" }
              ]
            }
            """,
            ["TiedGap"],
            ["SPEAKER_00"],
            1.5,
            2.5
        },
        {
            """
            {
              "words": [
                { "text": "Before", "start": 0.1, "end": 0.2 },
                { "text": "TouchLeft", "start": 2.0, "end": 2.3 },
                { "text": "NearLeft", "start": 2.4, "end": 2.6 },
                { "text": "NearRight", "start": 3.4, "end": 3.6 },
                { "text": "TouchRight", "start": 3.7, "end": 4.0 },
                { "text": "After", "start": 6.0, "end": 6.5 }
              ],
              "turns": [
                { "start": 1.0, "end": 2.0, "speaker": "SPEAKER_00" },
                { "start": 4.0, "end": 5.0, "speaker": "SPEAKER_01" }
              ]
            }
            """,
            ["Before", "TouchLeft", "NearLeft", "NearRight", "TouchRight", "After"],
            ["", "SPEAKER_00", "SPEAKER_00", "SPEAKER_01", "SPEAKER_01", ""],
            0.1,
            6.5
        },
        {
            """
            {
              "words": [
                { "text": "Tie", "start": 2.0, "end": 2.4 },
                { "text": "NearLong", "start": 5.1, "end": 5.2 },
                { "text": "Overlap", "start": 4.2, "end": 4.4 },
                { "text": "After", "start": 8.0, "end": 8.5 }
              ],
              "turns": [
                { "start": 0.0, "end": 1.0, "speaker": "SPEAKER_00" },
                { "start": 0.2, "end": 5.0, "speaker": "SPEAKER_01" },
                { "start": 2.0, "end": 2.5, "speaker": "SPEAKER_02" },
                { "start": 4.0, "end": 4.5, "speaker": "SPEAKER_03" },
                { "start": 6.0, "end": 7.0, "speaker": "SPEAKER_04" }
              ]
            }
            """,
            ["Tie", "NearLong", "Overlap", "After"],
            ["SPEAKER_01", "SPEAKER_01", "SPEAKER_01", ""],
            2.0,
            8.5
        },
        {
            """
            {
              "words": [
                { "text": "Third", "start": 2.9, "end": 3.0 },
                { "text": "First", "start": 0.1, "end": 0.2 },
                { "text": "Second", "start": 1.5, "end": 1.6 }
              ],
              "turns": [
                { "start": 0.0, "end": 1.0, "speaker": "SPEAKER_00" },
                { "start": 2.0, "end": 3.0, "speaker": "SPEAKER_01" }
              ]
            }
            """,
            ["Third", "First", "Second"],
            ["SPEAKER_01", "SPEAKER_00", "SPEAKER_01"],
            2.9,
            1.6
        },
        {
            """
            {
              "words": [
                { "text": "Inverted", "start": 8.821, "end": 8.721 }
              ],
              "turns": [
                { "start": 6.63, "end": 8.814, "speaker": "SPEAKER_07" },
                { "start": 8.781, "end": 8.823, "speaker": "SPEAKER_06" }
              ]
            }
            """,
            ["Inverted"],
            ["SPEAKER_07"],
            8.821,
            8.721
        },
        {
            """
            {
              "words": [
                { "text": "InvertedContained", "start": 5.0, "end": 3.0 },
                { "text": "ZeroTouch", "start": 2.0, "end": 2.0 },
                { "text": "OverlapTie", "start": 2.5, "end": 4.5 },
                { "text": "PointTouch", "start": 1.0, "end": 1.0 }
              ],
              "turns": [
                { "start": 1.0, "end": 2.0, "speaker": "SPEAKER_00" },
                { "start": 2.5, "end": 5.5, "speaker": "SPEAKER_01" },
                { "start": 2.5, "end": 5.5, "speaker": "SPEAKER_02" },
                { "start": 6.0, "end": 7.0, "speaker": "SPEAKER_03" }
              ]
            }
            """,
            ["InvertedContained", "ZeroTouch", "OverlapTie", "PointTouch"],
            ["SPEAKER_01", "SPEAKER_00", "SPEAKER_01", "SPEAKER_00"],
            5.0,
            1.0
        },
        {
            """
            {
              "words": [
                { "text": "InvertedTie", "start": 6.0, "end": 2.0 }
              ],
              "turns": [
                { "start": 3.0, "end": 4.0, "speaker": "SPEAKER_00" },
                { "start": 4.0, "end": 5.0, "speaker": "SPEAKER_01" }
              ]
            }
            """,
            ["InvertedTie"],
            ["SPEAKER_00"],
            6.0,
            2.0
        },
        {
            """
            {
              "words": [
                { "text": "ZeroTie", "start": 2.0, "end": 2.0 },
                { "text": "ZeroInside", "start": 2.5, "end": 2.5 }
              ],
              "turns": [
                { "start": 1.0, "end": 2.0, "speaker": "SPEAKER_00" },
                { "start": 2.0, "end": 3.0, "speaker": "SPEAKER_01" }
              ]
            }
            """,
            ["ZeroTie", "ZeroInside"],
            ["SPEAKER_00", "SPEAKER_01"],
            2.0,
            2.5
        },
    };

    [Theory]
    [MemberData(nameof(MergeCases))]
    public void Merge_preserves_words_and_times_and_assigns_the_overlapping_or_nearest_turn(
        string fixtureJson, string[] texts, string[] speakers, double firstStart, double lastEnd)
    {
        IReadOnlyList<MergedWord> merged = RunMergeProbe(fixtureJson);

        Assert.Equal(texts, merged.Select(word => word.Text));
        Assert.Equal(speakers, merged.Select(word => word.Speaker));
        Assert.Equal(firstStart, merged[0].Start);
        Assert.Equal(lastEnd, merged[^1].End);
    }

    [Fact]
    public void Order_words_sorts_by_start_then_end_and_keeps_valid_text_and_ties()
    {
        const string fixtureJson = """
            {
              "op": "order_words",
              "rawWords": [
                { "word": "Later", "start": 2.0, "end": 2.5 },
                { "word": "Long", "start": 1.0, "end": 1.8 },
                { "word": "TieA", "start": 1.0, "end": 1.2 },
                { "word": "  TieB  ", "start": 1.0, "end": 1.2 },
                { "word": "Short", "start": 1.0, "end": 1.1 },
                { "word": "Bad", "start": 2.0, "end": "x" },
                { "word": "   ", "start": 0.0, "end": 0.5 }
              ]
            }
            """;

        List<OrderedWord> ordered = RunOrderProbe(fixtureJson);

        string[] expectedTexts = ["Short", "TieA", "TieB", "Long", "Later"];
        double[] expectedStarts = [1.0, 1.0, 1.0, 1.0, 2.0];
        double[] expectedEnds = [1.1, 1.2, 1.2, 1.8, 2.5];
        Assert.Equal(expectedTexts, ordered.Select(word => word.Text));
        Assert.Equal(expectedStarts, ordered.Select(word => word.Start));
        Assert.Equal(expectedEnds, ordered.Select(word => word.End));
    }

    [Fact]
    public void Merge_marks_words_intersecting_multi_speaker_overlap_and_caps_the_nearest_gap()
    {
        const string fixtureJson = """
            {
              "words": [
                { "text": "Before", "start": 0.0, "end": 0.5 },
                { "text": "Crossing", "start": 0.5, "end": 1.5 },
                { "text": "Inside", "start": 1.2, "end": 1.8 },
                { "text": "After", "start": 2.5, "end": 2.9 },
                { "text": "Touch", "start": 3.2, "end": 3.4 },
                { "text": "Far", "start": 6.0, "end": 6.5 }
              ],
              "turns": [
                { "start": 0.0, "end": 2.0, "speaker": "SPEAKER_00" },
                { "start": 1.0, "end": 3.0, "speaker": "SPEAKER_01" },
                { "start": 4.0, "end": 5.0, "speaker": "SPEAKER_02" }
              ]
            }
            """;

        IReadOnlyList<MergedWord> merged = RunMergeProbe(fixtureJson);

        Assert.Equal(
            ["SPEAKER_00", "SPEAKER_00", "SPEAKER_00", "SPEAKER_01", "SPEAKER_01", ""],
            merged.Select(word => word.Speaker));
        Assert.Equal(
            [false, true, true, false, false, false],
            merged.Select(word => word.Overlap));
    }

    [Fact]
    public void Merge_scales_across_many_words_and_turns_without_scanning_each_turn()
    {
        const string fixtureJson = """
            { "op": "scale", "turns": 10000 }
            """;

        ScaleSummary summary = RunScaleProbe(fixtureJson);

        string[] firstTexts =
        [
            "w0_0", "w0_1", "w0_2", "w0_3", "w0_4", "w0_5", "w0_6", "w0_7", "w0_8", "w0_9",
        ];
        string[] firstSpeakers =
        [
            "SPEAKER_00", "SPEAKER_00", "SPEAKER_00", "SPEAKER_00", "SPEAKER_00",
            "SPEAKER_00", "SPEAKER_00", "SPEAKER_00", "SPEAKER_00", "SPEAKER_01",
        ];
        string[] lastTexts = ["w9999_8", "w9999_9"];
        string[] lastSpeakers = ["SPEAKER_00", ""];
        Assert.Equal(100000, summary.Count);
        Assert.Equal(firstTexts, summary.FirstWords.Select(word => word.Text));
        Assert.Equal(firstSpeakers, summary.FirstWords.Select(word => word.Speaker));
        Assert.Equal(lastTexts, summary.LastWords.Select(word => word.Text));
        Assert.Equal(lastSpeakers, summary.LastWords.Select(word => word.Speaker));
        Assert.Equal(33339, summary.Speakers["SPEAKER_00"]);
        Assert.Equal(33330, summary.Speakers["SPEAKER_01"]);
        Assert.Equal(33330, summary.Speakers["SPEAKER_02"]);
        Assert.Equal(1, summary.Speakers[""]);
    }

    [Fact]
    public void Merge_with_overlapping_turns_scales_without_scanning_every_intervening_turn()
    {
        const string fixtureJson = """
            { "op": "overlap_scale", "turns": 20000, "words": 50000 }
            """;

        ScaleSummary summary = RunScaleProbe(fixtureJson);

        Assert.Equal(50000, summary.Count);
        Assert.Equal(["v0", "v1"], summary.FirstWords.Select(word => word.Text));
        Assert.Equal(
            ["SPEAKER_LONG", "SPEAKER_LONG"],
            summary.FirstWords.Select(word => word.Speaker));
        Assert.Equal(
            ["v49998", "v49999"],
            summary.LastWords.Select(word => word.Text));
        Assert.Equal(
            ["SPEAKER_LONG", "SPEAKER_LONG"],
            summary.LastWords.Select(word => word.Speaker));
        Assert.Single(summary.Speakers);
        Assert.Equal(50000, summary.Speakers["SPEAKER_LONG"]);
    }

    private sealed record MergedWord(string Text, double Start, double End, string Speaker, bool Overlap);

    private sealed record OrderedWord(string Text, double Start, double End);

    private sealed record ScaleSummary(
        int Count,
        IReadOnlyList<MergedWord> FirstWords,
        IReadOnlyList<MergedWord> LastWords,
        IReadOnlyDictionary<string, int> Speakers);

    private static List<MergedWord> RunMergeProbe(string fixtureJson)
    {
        using JsonDocument document = JsonDocument.Parse(RunProbeProcess(fixtureJson));
        return ParseMergedWords(document.RootElement);
    }

    private static List<OrderedWord> RunOrderProbe(string fixtureJson)
    {
        using JsonDocument document = JsonDocument.Parse(RunProbeProcess(fixtureJson));
        return document.RootElement.EnumerateArray().Select(word => new OrderedWord(
            word.GetProperty("text").GetString()!,
            word.GetProperty("start").GetDouble(),
            word.GetProperty("end").GetDouble())).ToList();
    }

    private static ScaleSummary RunScaleProbe(string fixtureJson)
    {
        using JsonDocument document = JsonDocument.Parse(RunProbeProcess(fixtureJson));
        JsonElement root = document.RootElement;
        Dictionary<string, int> speakers = root.GetProperty("speakers").EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetInt32());
        return new ScaleSummary(
            root.GetProperty("count").GetInt32(),
            ParseMergedWords(root.GetProperty("firstWords")),
            ParseMergedWords(root.GetProperty("lastWords")),
            speakers);
    }

    private static List<MergedWord> ParseMergedWords(JsonElement words)
    {
        return words.EnumerateArray().Select(word => new MergedWord(
            word.GetProperty("text").GetString()!,
            word.GetProperty("start").GetDouble(),
            word.GetProperty("end").GetDouble(),
            word.GetProperty("speaker").GetString()!,
            word.TryGetProperty("overlap", out JsonElement overlap) && overlap.GetBoolean())).ToList();
    }

    private static string RunProbeProcess(string fixtureJson)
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
        return output;
    }
}
