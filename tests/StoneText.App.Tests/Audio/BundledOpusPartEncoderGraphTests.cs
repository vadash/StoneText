using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Audio;

/// <summary>
/// The filter graph and argument vector BundledOpusPartEncoder builds without spawning FFmpeg:
/// a positive seam gap pads its own source inside the graph, so the argument vector carries no
/// lavfi silence input.
/// </summary>
public sealed class BundledOpusPartEncoderGraphTests
{
    private static readonly string[] Sources =
        [@"C:\work\native\chunk-000000.mp3", @"C:\work\native\chunk-000001.mp3"];

    [Fact]
    public void A_positive_gap_pads_its_source_in_the_graph_and_adds_no_lavfi_input()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-gap");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string[] lines = File.ReadAllLines(graphPath);
        List<string> arguments = BundledOpusPartEncoder.EncodeArguments(request, graphPath);

        Assert.Equal(3, lines.Length);
        Assert.StartsWith("[0:a]", lines[0], StringComparison.Ordinal);
        Assert.Contains(",apad=pad_dur=0.2[in0];", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("[1:a]", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("apad", lines[1], StringComparison.Ordinal);
        Assert.Equal("[in0][in1]concat=n=2:v=0:a=1[out]", lines[2]);
        Assert.DoesNotContain(arguments, argument => argument.Contains("lavfi", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(arguments, argument => argument.Contains("anullsrc", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, arguments.Count(argument => argument == "-i"));
    }

    [Fact]
    public void A_part_with_no_positive_gap_adds_no_apad_filter()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-no-gap");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [0, 0],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string graph = File.ReadAllText(graphPath);

        Assert.DoesNotContain("apad", graph, StringComparison.Ordinal);
        Assert.Contains("[in0][in1]concat=n=2:v=0:a=1[out]", graph, StringComparison.Ordinal);
    }

    [Fact]
    public void Per_source_gain_inserts_volume_before_apad_and_omits_negligible_gain()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-volume");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            [Sources[0], Sources[1], @"C:\work\native\chunk-000002.wav"],
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0, 0],
            InputGainDb = [3.5, -4.95, 0.04],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string[] lines = File.ReadAllLines(graphPath);

        Assert.Equal(4, lines.Length);
        Assert.StartsWith("[0:a]", lines[0], StringComparison.Ordinal);
        Assert.Contains(",volume=3.5dB,apad=pad_dur=0.2[in0];", lines[0], StringComparison.Ordinal);
        Assert.True(
            lines[0].IndexOf(",volume=", StringComparison.Ordinal)
                < lines[0].IndexOf(",apad=", StringComparison.Ordinal));
        Assert.StartsWith("[1:a]", lines[1], StringComparison.Ordinal);
        Assert.Contains(",volume=-4.95dB[in1];", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("[2:a]", lines[2], StringComparison.Ordinal);
        Assert.DoesNotContain("volume", lines[2], StringComparison.Ordinal);
        Assert.Equal("[in0][in1][in2]concat=n=3:v=0:a=1[out]", lines[3]);
    }

    private const string EdgeTrimFilter =
        "silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,"
        + "afade=t=in:d=0.01,areverse,"
        + "silenceremove=start_periods=1:start_duration=0:start_threshold=-42dB:detection=peak,"
        + "afade=t=in:d=0.01,areverse";

    [Fact]
    public void Per_chunk_trim_and_micro_fades_run_before_volume_and_apad_when_enabled()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-trim");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            [Sources[0], Sources[1], @"C:\work\native\chunk-000002.wav"],
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0, 0],
            InputGainDb = [3.5, -4.95, 0.04],
            TrimChunkEdges = true,
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string[] lines = File.ReadAllLines(graphPath);

        Assert.Equal(4, lines.Length);
        Assert.StartsWith("[0:a]", lines[0], StringComparison.Ordinal);
        Assert.Contains(
            "," + EdgeTrimFilter + ",volume=3.5dB,apad=pad_dur=0.2,asetpts=N/SR/TB[in0];",
            lines[0],
            StringComparison.Ordinal);
        Assert.True(
            lines[0].IndexOf(",silenceremove=", StringComparison.Ordinal)
                < lines[0].IndexOf(",volume=", StringComparison.Ordinal));
        Assert.True(
            lines[0].IndexOf(",volume=", StringComparison.Ordinal)
                < lines[0].IndexOf(",apad=", StringComparison.Ordinal));
        Assert.Contains("," + EdgeTrimFilter + ",volume=-4.95dB[in1];", lines[1], StringComparison.Ordinal);
        Assert.Contains("," + EdgeTrimFilter + "[in2];", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void Per_chunk_trim_and_micro_fades_are_omitted_when_disabled()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-no-trim");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            GapAfterSourceMs = [200, 0],
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);
        string graph = File.ReadAllText(graphPath);

        Assert.DoesNotContain("silenceremove", graph, StringComparison.Ordinal);
        Assert.DoesNotContain("areverse", graph, StringComparison.Ordinal);
        Assert.DoesNotContain("afade", graph, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_pass_graphs_measure_with_json_and_build_linear_loudnorm_graphs()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-two-pass");
        string analysisPath = Path.Combine(directory, "analysis.filtergraph");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            TwoPassLoudnorm = true,
            TargetLoudnessLufs = -17,
            LoudnormPreChainFilter = "highpass=f=80,deesser=i=0.25:m=0.4:f=0.5:s=0.4",
            LoudnormPostChainFilter = "afade=t=in:ss=0:d=0.015",
            ChainFilter = "highpass=f=80,loudnorm=I=-17:LRA=7:TP=-1.0",
        };
        var measurement = new LoudnormMeasurement(-20.5, -2.0, 8.0, -34.2, 0.5);

        BundledOpusPartEncoder.WriteAnalysisFilterGraph(analysisPath, request);
        BundledOpusPartEncoder.WriteLinearFilterGraph(graphPath, request, measurement);

        string analysis = File.ReadAllText(analysisPath).TrimEnd();
        string linear = File.ReadAllText(graphPath).TrimEnd();
        Assert.EndsWith(
            "highpass=f=80,deesser=i=0.25:m=0.4:f=0.5:s=0.4,loudnorm=I=-17:LRA=7:TP=-1.0:print_format=json[out]",
            analysis,
            StringComparison.Ordinal);
        Assert.DoesNotContain("afade", analysis, StringComparison.Ordinal);
        Assert.EndsWith(
            "highpass=f=80,deesser=i=0.25:m=0.4:f=0.5:s=0.4,"
                + "loudnorm=I=-17:LRA=7:TP=-1.0:measured_I=-20.5:measured_TP=-2:measured_LRA=8:"
                + "measured_thresh=-34.2:offset=0.5:linear=true,afade=t=in:ss=0:d=0.015,"
                + "aresample=24000,asetpts=N/SR/TB[out]",
            linear,
            StringComparison.Ordinal);

        List<string> analysisArguments = BundledOpusPartEncoder.AnalysisArguments(request, analysisPath);
        Assert.Equal(["-f", "null", "-"], analysisArguments[^3..]);
        Assert.DoesNotContain("libopus", analysisArguments);
        Assert.DoesNotContain("-c:a", analysisArguments);
        List<string> encodeArguments = BundledOpusPartEncoder.EncodeArguments(request, graphPath);
        Assert.True(
            string.Join(' ', encodeArguments.Select(ToolProcess.QuoteArgument)).Length
                > string.Join(' ', analysisArguments.Select(ToolProcess.QuoteArgument)).Length,
            "The pass-2 encode command line must stay longer than the pass-1 analysis command line.");
    }

    [Fact]
    public void A_chain_graph_resamples_back_to_24_khz_before_timestamps()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-resample");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.m4a"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            ChainFilter = "highpass=f=80,loudnorm=I=-17:LRA=7:TP=-1.0",
            Container = OutputPolicy.M4bContainer,
        };

        BundledOpusPartEncoder.WriteFilterGraph(graphPath, request);

        Assert.EndsWith(
            "[cat];[cat]highpass=f=80,loudnorm=I=-17:LRA=7:TP=-1.0,aresample=24000,asetpts=N/SR/TB[out]",
            File.ReadAllText(graphPath).TrimEnd(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_extended_tags_request_travels_in_an_ffmetadata_file_not_the_command_line()
    {
        string directory = WorkPaths.NewCaseDirectory("opus-graph-tags");
        string graphPath = Path.Combine(directory, "part.filtergraph");
        var request = new PartEncodingRequest(
            Path.Combine(directory, "000100.opus"),
            Sources,
            directory,
            48000,
            7,
            "000100",
            1)
        {
            Album = "The Test Book",
            Artist = "Jane Author",
            ChapterTitle = "Chapter One (Part 1/2)",
            TrackTotal = 12,
            CoverImagePath = Path.Combine(directory, "cover.png"),
            CoverMediaType = "image/png",
        };

        List<string> arguments = BundledOpusPartEncoder.EncodeArguments(request, graphPath);

        Assert.Contains("ffmetadata", arguments);
        Assert.Equal(3, arguments.Count(argument => argument == "-i"));
        int metadataIndex = arguments.IndexOf("-map_metadata");
        Assert.True(metadataIndex >= 0, "The encode carries no mapped metadata input.");
        Assert.Equal("2", arguments[metadataIndex + 1]);
        Assert.DoesNotContain(arguments, argument => argument.Length > 1000);
        Assert.DoesNotContain(arguments, argument => argument.Contains("metadata_block_picture", StringComparison.Ordinal));
        Assert.EndsWith(".opus", arguments[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void VorbisPicture_builds_a_flac_picture_block_from_png_bytes()
    {
        byte[] png = PngBytes(width: 4, height: 3);

        byte[] block = VorbisPicture.Build(png, "image/png");

        Assert.Equal(3, ReadBe32(block, 0));
        int mimeLength = ReadBe32(block, 4);
        Assert.Equal("image/png", System.Text.Encoding.ASCII.GetString(block, 8, mimeLength));
        int cursor = 8 + mimeLength;
        Assert.Equal(0, ReadBe32(block, cursor));
        cursor += 4;
        Assert.Equal(4, ReadBe32(block, cursor));
        Assert.Equal(3, ReadBe32(block, cursor + 4));
        Assert.Equal(24, ReadBe32(block, cursor + 8));
        Assert.Equal(0, ReadBe32(block, cursor + 12));
        Assert.Equal(png.Length, ReadBe32(block, cursor + 16));
        Assert.Equal(png, block[(cursor + 20)..]);
    }

    [Fact]
    public void VorbisPicture_reads_jpeg_dimensions_and_falls_back_when_unknown()
    {
        byte[] jpeg = JpegBytes(width: 4, height: 3);

        byte[] block = VorbisPicture.Build(jpeg, "image/jpeg");

        int mimeLength = ReadBe32(block, 4);
        Assert.Equal("image/jpeg", System.Text.Encoding.ASCII.GetString(block, 8, mimeLength));
        int cursor = 8 + mimeLength + 4;
        Assert.Equal(4, ReadBe32(block, cursor));
        Assert.Equal(3, ReadBe32(block, cursor + 4));

        byte[] unknown = VorbisPicture.Build([1, 2, 3], "image/png");
        int unknownMimeLength = ReadBe32(unknown, 4);
        int unknownCursor = 8 + unknownMimeLength + 4;
        Assert.Equal(0, ReadBe32(unknown, unknownCursor));
        Assert.Equal(0, ReadBe32(unknown, unknownCursor + 4));
    }

    private static int ReadBe32(byte[] bytes, int offset) =>
        System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt32(bytes, offset));

    private static byte[] PngBytes(int width, int height)
    {
        byte[] bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        WriteBe32(bytes, 16, width);
        WriteBe32(bytes, 20, height);
        return bytes;
    }

    private static byte[] JpegBytes(int width, int height)
    {
        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        bytes.AddRange(new byte[14]);
        bytes.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08]);
        bytes.Add((byte)(height >> 8));
        bytes.Add((byte)height);
        bytes.Add((byte)(width >> 8));
        bytes.Add((byte)width);
        bytes.AddRange(new byte[10]);
        return [.. bytes];
    }

    private static void WriteBe32(byte[] bytes, int offset, int value)
    {
        bytes[offset] = (byte)(value >> 24);
        bytes[offset + 1] = (byte)(value >> 16);
        bytes[offset + 2] = (byte)(value >> 8);
        bytes[offset + 3] = (byte)value;
    }
}
