using StoneText.App.Audio;
using StoneText.App.Conversion;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The export spawn budget: every planned part must fit inside one Windows process command line.
/// CreateProcessW caps lpCommandLine at 32,767 characters, and ToolProcess hands the joined,
/// quoted argument vector to WinProcess.StartSuspended unchanged. A chapter whose source paths
/// alone push the assembled vector past the planner's budget must split until each part fits.
/// This fixture uses 240 chunks across 13,993 characters under the portable install path length,
/// builds the export's PartEncodingRequest from each planned part, and measures the exact quoted
/// BundledOpusPartEncoder.EncodeArguments vector with ToolProcess.QuoteArgument.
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
        SynthesisChunk[] chunks = ChapterPartPlannerTests.ChunksAcross(65, 240, 13_993);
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
    /// The length ToolProcess hands to CreateProcess for this part: the argument vector
    /// BundledOpusPartEncoder.EncodeArguments builds from the export's request shape, each
    /// argument quoted by ToolProcess.QuoteArgument and joined with single spaces. Sources, the
    /// temporary output, and the filter graph use the export run's layout under the fixture's
    /// portable data root.
    /// </summary>
    private static int CommandLineLength(PlannedPart part, OutputPolicy policy)
    {
        string workDirectory = Path.Combine(DataRoot, "work", ConversionId);
        string nativeDirectory = Path.Combine(workDirectory, "native");
        string tempDirectory = Path.Combine(workDirectory, "tmp");
        string destination = Path.Combine(DataRoot, "books", BookFolder, part.FileName);
        string temporary = destination + "." + FixedGuid + ".tmp";
        int[] gaps = [.. part.Chunks.Select(chunk => policy.GapAfterMs(chunk.Seam))];
        var request = new PartEncodingRequest(
            temporary,
            [.. part.Chunks.Select(chunk => Path.GetFullPath(Path.Combine(nativeDirectory, chunk.ChunkId + ".mp3")))],
            tempDirectory,
            policy.NominalBitrateBps,
            policy.CompressionLevel,
            part.FileStem,
            part.TrackNumber)
        {
            GapAfterSourceMs = gaps,
            ChainFilter = AudioChainFilter.Build(policy),
            TrimChunkEdges = policy.SilenceRemovalEnabled,
            Album = "book",
            ChapterTitle = "Chapter 65",
            TrackTotal = 2,
        };
        string graphPath = BundledOpusPartEncoder.FilterGraphPath(tempDirectory, temporary, FixedGuid);
        List<string> arguments = BundledOpusPartEncoder.EncodeArguments(request, graphPath);
        return string.Join(' ', arguments.Select(ToolProcess.QuoteArgument)).Length;
    }
}
