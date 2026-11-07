using System.Globalization;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The export spawn budget: every planned part must fit inside one Windows process command line.
/// CreateProcessW caps lpCommandLine at 32,767 characters, and ToolProcess hands the joined,
/// quoted argument vector to WinProcess.StartSuspended unchanged. The live conversion 03e06bd2
/// fails exactly here: its chapter 217 (spine 65) is 174 chunks and 13,993 characters, so the
/// fixed 54,000-character rule plans it as one part, and 174 input paths plus 150 seam gaps build
/// a 35,201-character line. This fixture reproduces the same part shape and the same portable
/// install path length, then measures the exact vector RunEncode builds for each planned part.
/// </summary>
public sealed class ChapterPartSpawnBudgetTests
{
    /// <summary>CreateProcessW's hard limit for the lpCommandLine string.</summary>
    private const int WindowsCommandLineLimit = 32_767;

    private const string DataRoot = @"C:\Users\owner\AppData\Local\StoneText\StoneText-6.0.0-win-x64\data";

    private const string ConversionId = "03e06bd2-ab84-47fd-83e5-0ae39ff2dca6";

    private const string BookFolder =
        "New Life As A Max Level Archmage_154_to_217--03e06bd2-ab84-47fd-83e5-0ae39ff2dca6";

    /// <summary>Fixed stand-in for the GUIDs in the temporary output and filter-graph names.</summary>
    private const string FixedGuid = "00000000000000000000000000000000";

    [Fact]
    public void Every_planned_part_fits_one_Windows_command_line()
    {
        SynthesisChunk[] chunks = ChapterPartPlannerTests.ChunksAcross(65, 174, 13_993);
        for (int index = 0; index < chunks.Length; index++)
        {
            chunks[index] = chunks[index] with
            {
                Seam = index < 44 ? SeamClass.Paragraph : index < 150 ? SeamClass.Sentence : SeamClass.None,
            };
        }
        ConversionSnapshot snapshot = ChapterPartPlannerTests.Snapshot([ChapterPartPlannerTests.Chapter(65)], chunks);

        PartPlan plan = ChapterPartPlanner.Plan(snapshot);

        Assert.NotEmpty(plan.Parts);
        foreach (PlannedPart part in plan.Parts)
        {
            int length = CommandLineLength(part, snapshot.OutputPolicy);
            Assert.True(
                length < WindowsCommandLineLimit,
                $"Part {part.FileName} with {part.Chunks.Count} chunks builds a {length}-character FFmpeg "
                + $"command line; CreateProcessW accepts at most {WindowsCommandLineLimit}.");
        }
    }

    /// <summary>
    /// The length ToolProcess would hand to CreateProcess for this part: the argument vector
    /// BundledOpusPartEncoder.RunEncode passes to ToolProcess.Run, each argument quoted by
    /// ToolProcess.QuoteArgument and joined with single spaces. Sources, the temporary output, and
    /// the filter graph use the export run's layout under the fixture's portable data root.
    /// </summary>
    private static int CommandLineLength(PlannedPart part, OutputPolicy policy)
    {
        string workDirectory = Path.Combine(DataRoot, "work", ConversionId);
        string destination = Path.Combine(DataRoot, "books", BookFolder, part.FileName);
        string temporary = destination + "." + FixedGuid + ".tmp";
        string graphPath = Path.Combine(workDirectory, "tmp", $"part-{part.FileStem}-{FixedGuid}.filtergraph");
        List<string> arguments =
        [
            "-hide_banner",
            "-nostdin",
            "-v", "error",
            "-y",
            .. part.Chunks.SelectMany(chunk => new[] { "-i", NativeAudioPath(workDirectory, chunk) }),
            .. GapArguments(part.Chunks, policy),
            "-/filter_complex", graphPath,
            "-map", "[out]",
            "-map_metadata", "-1",
            "-c:a", "libopus",
            "-b:a", policy.NominalBitrateBps.ToString(CultureInfo.InvariantCulture),
            "-vbr", "on",
            "-ac", "1",
            "-compression_level", policy.CompressionLevel.ToString(CultureInfo.InvariantCulture),
            "-application", "audio",
            "-metadata", "title=" + part.FileStem,
            "-metadata", "track=" + part.TrackNumber.ToString(CultureInfo.InvariantCulture),
            "-f", "ogg",
            temporary,
        ];
        return string.Join(' ', arguments.Select(ToolProcess.QuoteArgument)).Length;
    }

    /// <summary>
    /// The committed native audio path the export resolves for one chunk. The provider container
    /// is a fixed extension here because only the path length is measured and every native format
    /// uses a three-letter extension.
    /// </summary>
    private static string NativeAudioPath(string workDirectory, SynthesisChunk chunk) =>
        Path.GetFullPath(Path.Combine(workDirectory, "native", chunk.ChunkId + ".wav"));

    /// <summary>One lavfi silence input per positive seam gap, exactly as RunEncode appends them.</summary>
    private static IEnumerable<string> GapArguments(IReadOnlyList<SynthesisChunk> chunks, OutputPolicy policy)
    {
        foreach (SynthesisChunk chunk in chunks)
        {
            int gap = chunk.Seam switch
            {
                SeamClass.Paragraph => policy.ParagraphGapMs,
                SeamClass.Sentence => policy.SentenceGapMs,
                _ => 0,
            };
            if (gap <= 0)
                continue;
            yield return "-f";
            yield return "lavfi";
            yield return "-t";
            yield return (gap / 1000.0).ToString(CultureInfo.InvariantCulture);
            yield return "-i";
            yield return "anullsrc=channel_layout=mono:sample_rate=24000";
        }
    }
}
