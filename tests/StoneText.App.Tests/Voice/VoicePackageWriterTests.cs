using System.Text.Json;
using System.Text.RegularExpressions;
using Serilog.Events;
using StoneText.App.Audio;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The voice package writer at its own seam: one package folder per save, kept clips only,
/// verbatim transcripts, golden-frozen loudness, mono 24 kHz pool audio, and user-line failures.
/// The recording runner stands in for the bundled FFmpeg child, so no process spawns.
/// </summary>
public sealed class VoicePackageWriterTests
{
    private const string MeasureJson = """
        {
          "input_i" : "-20.50",
          "input_tp" : "-2.00",
          "input_lra" : "8.00",
          "input_thresh" : "-34.20",
          "target_offset" : "0.50"
        }
        """;

    private const string MeasureNoise = """
        [Parsed_ebur128_0 @ 00000201535110c0] Summary:

          Integrated loudness:
            I:         -15.7 LUFS
            Threshold: -26.0 LUFS

          Loudness range:
            LRA:         1.3 LU
            Threshold: -35.7 LUFS

          True peak:
            Peak:       -3.5 dBFS
        [Parsed_loudnorm_1 @ 00000201535111c0]
        """;

    private const string MeasureTail = """
        [out#0/null @ 0000020153510b80] video:0KiB audio:3750KiB subtitle:0KiB other streams:0KiB global headers:0KiB muxing overhead: unknown
        size=N/A time=00:00:06.00 bitrate=N/A speed=33.7x elapsed=0:00:00.14
        """;

    private static readonly string[] AllowedFilters = ["loudnorm", "highpass", "lowpass", "aresample", "aformat", "ebur128"];

    private static readonly string[] ForbiddenFilters =
    [
        "ffmpeg-normalize", "ffmpeg_normalize", "afftdn", "arnndn", "anlmdn",
        "equalizer", "firequalizer", "highshelf", "lowshelf", "acompressor",
        "aecho", "areverb", "adereverb", "treble=", "bass=",
    ];

    [Fact]
    public void Save_writes_one_package_folder_with_kept_clips_verbatim_transcripts_and_metadata()
    {
        string area = WorkPaths.NewCaseDirectory("voice-package");
        Fixture fixture = Fixture.Create(area);
        VoicePackageRequest request = fixture.Request("Test Voice", "A note on the voice.");

        VoicePackageSaveResult result = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(request, CancellationToken.None);

        string[] subfolders = Directory.GetDirectories(area);
        Assert.Single(subfolders);
        Assert.Equal(subfolders[0], result.PackageDirectory);
        Assert.Equal(
            ["clip-000000.wav", "clip-000001.wav", "clip-000002.wav"],
            result.ClipFiles.Select(Path.GetFileName).OrderBy(name => name));
        foreach (VoicePackageClip clip in request.KeptClips)
        {
            string sidecar = Path.Combine(result.PackageDirectory, $"clip-{clip.Index:D6}.txt");
            Assert.Equal(clip.Transcript, File.ReadAllText(sidecar));
        }
        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(result.MetadataPath));
        JsonElement root = metadata.RootElement;
        Assert.Equal("Test Voice", root.GetProperty("name").GetString());
        Assert.Equal("A note on the voice.", root.GetProperty("note").GetString());
        Assert.False(root.GetProperty("built_in").GetBoolean());
        string[] transcripts = root.GetProperty("clips").EnumerateArray()
            .OrderBy(entry => entry.GetProperty("index").GetInt32())
            .Select(entry => entry.GetProperty("transcript").GetString()!)
            .ToArray();
        Assert.Equal(request.KeptClips.Select(clip => clip.Transcript), transcripts);
        Assert.Single(root.GetProperty("clips").EnumerateArray(), entry => entry.GetProperty("golden").GetBoolean());
    }

    [Fact]
    public void Loudnorm_is_two_pass_with_frozen_golden_targets_and_measured_values()
    {
        string area = WorkPaths.NewCaseDirectory("voice-golden");
        Fixture fixture = Fixture.Create(area);
        VoicePackageRequest request = fixture.Request("Golden Match", "");

        new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run).Save(request, CancellationToken.None);

        List<VoicePackageClip> ordered = request.KeptClips.OrderBy(clip => clip.Index).ToList();
        List<RecordedCall> assemblies = fixture.Runner.Assemblies;
        List<RecordedCall> measures = fixture.Runner.Measures;
        Assert.Equal(1 + ordered.Count, assemblies.Count);
        Assert.Equal(1 + ordered.Count, measures.Count);
        Assert.Equal(ordered.Count, fixture.Runner.Encodes.Count);
        Assert.True(fixture.Runner.Calls.IndexOf(assemblies[0]) < fixture.Runner.Calls.IndexOf(measures[0]));
        Assert.True(fixture.Runner.Calls.IndexOf(measures[0]) < fixture.Runner.Calls.IndexOf(assemblies[1]));
        foreach (RecordedCall call in measures.Concat(fixture.Runner.Encodes))
        {
            Assert.Empty(FlagValues(call.Arguments, "-ss"));
            Assert.Empty(FlagValues(call.Arguments, "-t"));
        }
        Assert.Equal(
            ["assembly-golden.wav"],
            [.. assemblies
                .Select(call => Path.GetFileName(call.Arguments[^1]))
                .Where(name => name.StartsWith("assembly-", StringComparison.Ordinal))
                .Take(1)]);
        foreach (RecordedCall encode in fixture.Runner.Encodes)
        {
            string graph = FlagValues(encode.Arguments, "-af").Single();
            Assert.Contains("I=-20.50", graph);
            Assert.Contains("TP=-2.00", graph);
            Assert.Contains("LRA=8.00", graph);
            Assert.Contains("linear=true", graph);
            Assert.Contains("measured_I=-20.50", graph);
            Assert.Contains("measured_TP=-2.00", graph);
            Assert.Contains("measured_LRA=8.00", graph);
            Assert.Contains("measured_thresh=-34.20", graph);
        }
        foreach (VoicePackageClip clip in ordered)
        {
            string assembled = Path.Combine(area, "golden-match", $"assembly-{clip.Index:D6}.wav");
            RecordedCall measure = measures.Single(call =>
                FlagValues(call.Arguments, "-i").SequenceEqual([assembled]));
            RecordedCall encode = fixture.Runner.Encodes.Single(call =>
                FlagValues(call.Arguments, "-i").SequenceEqual([assembled]));
            Assert.Equal(2 * clip.Pieces!.Count + 1, CountOf(
                ArgumentAfter(
                    fixture.Runner.Assemblies.Single(call =>
                        string.Equals(call.Arguments[^1], assembled, StringComparison.Ordinal)).Arguments,
                    "-filter_complex"),
                "atrim=start="));
            Assert.True(fixture.Runner.Calls.IndexOf(measure) < fixture.Runner.Calls.IndexOf(encode));
        }
    }

    [Fact]
    public void Assembly_cuts_every_piece_span_and_pads_both_edges_with_exactly_300ms_of_silence()
    {
        string area = WorkPaths.NewCaseDirectory("voice-assembly");
        Fixture fixture = Fixture.Create(area);
        var clip = new VoicePackageClip(
            0,
            1.0,
            5.1,
            "one, two, three.",
            true,
            [
                new VoicePiece("001", 1.0, 2.0, "one,"),
                new VoicePiece("001", 2.5, 3.5, "two,"),
                new VoicePiece("001", 4.0, 5.0, "three."),
            ]);
        VoicePackageRequest request = fixture.Request("Assembly Voice", "") with
        {
            KeptClips = [clip],
        };

        VoicePackageSaveResult result = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(request, CancellationToken.None);

        RecordedCall encode = fixture.Runner.Encodes.Single();
        string assembled = ArgumentAfter(encode.Arguments, "-i");
        Assert.Equal("assembly-000000.wav", Path.GetFileName(assembled));
        RecordedCall assembly = fixture.Runner.Calls.Single(call =>
            call.Arguments.Contains("-filter_complex")
            && string.Equals(call.Arguments[^1], assembled, StringComparison.Ordinal));
        string graph = ArgumentAfter(assembly.Arguments, "-filter_complex");

        Assert.Contains("atrim=start=1:end=2", graph);
        Assert.Contains("atrim=start=2.5:end=3.5", graph);
        Assert.Contains("atrim=start=4:end=5", graph);
        Assert.Equal(4, CountOf(graph, "anullsrc"));
        Assert.Equal(4, CountOf(graph, "atrim=start=0:end=0.3"));
        Assert.Contains("detection=peak", graph);
        Assert.Contains("-40dB", graph);
        Assert.Contains("concat=n=7:v=0:a=1", graph);
        string chain = graph[graph.LastIndexOf(';')..];
        int lead = chain.IndexOf("[j0]", StringComparison.Ordinal);
        int first = chain.IndexOf("[p0]", StringComparison.Ordinal);
        int firstJoin = chain.IndexOf("[j1]", StringComparison.Ordinal);
        int second = chain.IndexOf("[p1]", StringComparison.Ordinal);
        int secondJoin = chain.IndexOf("[j2]", StringComparison.Ordinal);
        int third = chain.IndexOf("[p2]", StringComparison.Ordinal);
        int trail = chain.IndexOf("[j3]", StringComparison.Ordinal);
        Assert.True(lead < first && first < firstJoin && firstJoin < second && second < secondJoin
            && secondJoin < third && third < trail);
        Assert.Equal(["[out]"], FlagValues(assembly.Arguments, "-map"));
        Assert.Equal(
            [assembled],
            FlagValues(
                fixture.Runner.Calls.Single(call =>
                    call.Arguments.Any(argument => argument.Contains("loudnorm=print_format=json", StringComparison.Ordinal))
                    && FlagValues(call.Arguments, "-i").SequenceEqual([assembled])).Arguments,
                "-i"));
        Assert.Empty(Directory.GetFiles(result.PackageDirectory, "assembly-*.wav"));
    }

    [Fact]
    public void A_clip_without_pieces_is_refused_before_any_child_runs()
    {
        string area = WorkPaths.NewCaseDirectory("voice-no-pieces");
        Fixture fixture = Fixture.Create(area);
        VoicePackageRequest request = fixture.Request("No Pieces", "") with
        {
            KeptClips = [new VoicePackageClip(0, 0, 6.0, "a lonely clip.", true)],
        };

        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(() =>
            new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run).Save(request, CancellationToken.None));

        Assert.Contains("pieces", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Runner.Calls);
    }

    [Fact]
    public void Encodes_are_mono_24khz_wav()
    {
        string area = WorkPaths.NewCaseDirectory("voice-shape");
        Fixture fixture = Fixture.Create(area);

        new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(fixture.Request("Native Shape", ""), CancellationToken.None);

        Assert.Equal(3, fixture.Runner.Encodes.Count);
        foreach (RecordedCall encode in fixture.Runner.Encodes)
        {
            Assert.Equal(["1"], FlagValues(encode.Arguments, "-ac"));
            Assert.Equal(["24000"], FlagValues(encode.Arguments, "-ar"));
            Assert.Equal(["pcm_s16le"], FlagValues(encode.Arguments, "-c:a"));
            string graph = FlagValues(encode.Arguments, "-af").Single();
            Assert.Contains("aresample=24000", graph);
            Assert.Contains("channel_layouts=mono", graph);
            Assert.Contains("highpass=f=80", graph);
            Assert.Contains("lowpass=f=10000", graph);
        }
    }

    [Fact]
    public void Filter_graphs_name_only_the_allow_listed_filters_through_the_bundled_binary()
    {
        string area = WorkPaths.NewCaseDirectory("voice-filters");
        Fixture fixture = Fixture.Create(area);

        new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(fixture.Request("Filter Watch", ""), CancellationToken.None);

        Assert.NotEmpty(fixture.Runner.Calls);
        foreach (RecordedCall call in fixture.Runner.Calls)
        {
            Assert.Equal(fixture.FfmpegPath, call.Executable);
            foreach (string graph in FlagValues(call.Arguments, "-af"))
            {
                foreach (string name in FilterNames(graph))
                    Assert.Contains(name, AllowedFilters);
            }
        }
        string joined = string.Join(" ", fixture.Runner.Calls.SelectMany(call => call.Arguments)).ToLowerInvariant();
        foreach (string forbidden in ForbiddenFilters)
            Assert.DoesNotContain(forbidden, joined);
    }

    [Fact]
    public void Missing_source_fails_with_a_user_line()
    {
        string area = WorkPaths.NewCaseDirectory("voice-missing-source");
        Fixture fixture = Fixture.Create(area);
        VoicePackageRequest request = fixture.Request("Gone Source", "") with
        {
            SourcePath = Path.Combine(area, "no-such-chapter.mp3"),
        };

        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(() =>
            new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run).Save(request, CancellationToken.None));

        Assert.NotEqual("", failure.Message);
        Assert.Empty(fixture.Runner.Calls);
    }

    [Fact]
    public void Missing_golden_fails_with_a_user_line()
    {
        string area = WorkPaths.NewCaseDirectory("voice-missing-golden");
        Fixture fixture = Fixture.Create(area);
        VoicePackageRequest request = fixture.Request("No Golden", "") with
        {
            KeptClips = Fixture.Clips().Select(clip => clip with { IsGolden = false }).ToList(),
        };

        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(() =>
            new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run).Save(request, CancellationToken.None));

        Assert.Contains("golden", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Runner.Calls);
    }

    [Fact]
    public void Golden_targets_outside_loudnorm_ranges_are_clamped_but_measured_values_are_verbatim()
    {
        string area = WorkPaths.NewCaseDirectory("voice-clamp");
        Fixture fixture = Fixture.Create(area);
        fixture.Runner.MeasureOutput = """
            [Parsed_loudnorm_1 @ 0x0]
            {
              "input_i" : "-40.00",
              "input_tp" : "-20.00",
              "input_lra" : "0.00",
              "input_thresh" : "-50.00"
            }
            """;

        new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(fixture.Request("Quiet Voice", ""), CancellationToken.None);

        foreach (RecordedCall encode in fixture.Runner.Encodes)
        {
            string graph = FlagValues(encode.Arguments, "-af").Single();
            Assert.Contains("I=-40.00", graph);
            Assert.Contains("TP=-9.00", graph);
            Assert.Contains("LRA=1.00", graph);
            Assert.Contains("measured_TP=-20.00", graph);
            Assert.Contains("measured_LRA=0.00", graph);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("""
        {
          "input_i" : "-inf",
          "input_tp" : "-inf",
          "input_lra" : "0.00",
          "input_thresh" : "-inf",
          "target_offset" : "0.00"
        }
        """)]
    public void Unusable_loudness_scan_saves_the_pool_without_normalization(string scanOutput)
    {
        string area = WorkPaths.NewCaseDirectory("voice-no-measure");
        Fixture fixture = Fixture.Create(area);
        fixture.Runner.MeasureOutput = scanOutput;
        using var logs = new LogCapture();

        VoicePackageSaveResult result = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(fixture.Request("Unmeasured Voice", ""), CancellationToken.None);

        IReadOnlyList<LogEvent> degradations = logs.WithMessage("without loudness normalization");
        Assert.NotEmpty(degradations);
        Assert.All(degradations, logEvent => Assert.Equal(LogEventLevel.Warning, logEvent.Level));
        Assert.DoesNotContain(logs.Events, logEvent => logEvent.Level == LogEventLevel.Error);
        Assert.Equal(3, result.ClipFiles.Count);
        Assert.True(File.Exists(result.MetadataPath));
        Assert.Equal(3, fixture.Runner.Encodes.Count);
        foreach (RecordedCall encode in fixture.Runner.Encodes)
        {
            string graph = FlagValues(encode.Arguments, "-af").Single();
            Assert.DoesNotContain("loudnorm", graph);
            Assert.Contains("highpass=f=80", graph);
            Assert.Contains("aresample=24000", graph);
            Assert.Contains("channel_layouts=mono", graph);
        }
    }

    [Fact]
    public void Failed_encode_fails_with_a_user_line_and_commits_no_metadata()
    {
        string area = WorkPaths.NewCaseDirectory("voice-encode-fails");
        Fixture fixture = Fixture.Create(area);
        fixture.Runner.FailEncodes = true;

        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(() =>
            new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
                .Save(fixture.Request("Broken Encode", ""), CancellationToken.None));

        Assert.NotEqual("", failure.Message);
        Assert.False(File.Exists(Path.Combine(area, "broken-encode", "voice.json")));
    }

    [Fact]
    public void Unreadable_tools_fail_with_a_user_line_before_any_child_runs()
    {
        string area = WorkPaths.NewCaseDirectory("voice-tools-missing");
        Fixture fixture = Fixture.Create(area);
        var tools = new FfmpegTools(
            Path.Combine(area, "no-ffmpeg.exe"),
            Path.Combine(area, "no-ffprobe.exe"));

        VoicePackageSaveException failure = Assert.Throws<VoicePackageSaveException>(() =>
            new BundledVoicePackageWriter(tools, fixture.Runner.Run)
                .Save(fixture.Request("No Tools", ""), CancellationToken.None));

        Assert.NotEqual("", failure.Message);
        Assert.Empty(fixture.Runner.Calls);
    }

    [Fact]
    public void Resaving_the_same_name_replaces_content_in_the_same_folder()
    {
        string area = WorkPaths.NewCaseDirectory("voice-identity");
        Fixture fixture = Fixture.Create(area);
        var writer = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run);

        VoicePackageSaveResult first = writer.Save(fixture.Request("Same Voice", ""), CancellationToken.None);
        VoicePackageRequest second = fixture.Request("Same Voice", "") with
        {
            KeptClips = Fixture.Clips().Select(clip => clip.Index == 1
                ? clip with { Transcript = "edited second clip." }
                : clip).ToList(),
        };
        VoicePackageSaveResult resaved = writer.Save(second, CancellationToken.None);

        Assert.Equal(first.PackageDirectory, resaved.PackageDirectory);
        Assert.Single(Directory.GetDirectories(area));
        Assert.Equal(
            "edited second clip.",
            File.ReadAllText(Path.Combine(resaved.PackageDirectory, "clip-000001.txt")));
    }

    [Fact]
    public void Renaming_with_the_saved_id_keeps_the_same_folder()
    {
        string area = WorkPaths.NewCaseDirectory("voice-rename");
        Fixture fixture = Fixture.Create(area);
        var writer = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run);

        VoicePackageSaveResult first = writer.Save(fixture.Request("First Name", ""), CancellationToken.None);
        string savedId = Path.GetFileName(first.PackageDirectory);
        VoicePackageSaveResult renamed = writer.Save(
            fixture.Request("Second Name", "") with { PackageId = savedId }, CancellationToken.None);

        Assert.Equal(first.PackageDirectory, renamed.PackageDirectory);
        Assert.Single(Directory.GetDirectories(area));
    }

    [Theory]
    [InlineData("con", "voice-con")]
    [InlineData("aux", "voice-aux")]
    [InlineData("COM1", "voice-com1")]
    public void Slug_never_returns_a_reserved_device_name(string name, string expected)
    {
        Assert.Equal(expected, BundledVoicePackageWriter.ToSlug(name));
    }

    [Fact]
    public void Slug_caps_at_eighty_characters()
    {
        Assert.Equal(80, BundledVoicePackageWriter.ToSlug(new string('a', 200)).Length);
    }

    [Fact]
    public void Resaving_with_fewer_keeps_removes_the_stale_pool_files()
    {
        string area = WorkPaths.NewCaseDirectory("voice-prune");
        Fixture fixture = Fixture.Create(area);
        var writer = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run);

        VoicePackageSaveResult first = writer.Save(fixture.Request("Prune Voice", ""), CancellationToken.None);
        string savedId = Path.GetFileName(first.PackageDirectory);
        VoicePackageRequest second = fixture.Request("Prune Voice", "") with
        {
            PackageId = savedId,
            KeptClips = Fixture.Clips().Take(2).ToList(),
        };
        VoicePackageSaveResult resaved = writer.Save(second, CancellationToken.None);

        Assert.Equal(first.PackageDirectory, resaved.PackageDirectory);
        Assert.False(File.Exists(Path.Combine(resaved.PackageDirectory, "clip-000002.wav")));
        Assert.False(File.Exists(Path.Combine(resaved.PackageDirectory, "clip-000002.txt")));
        Assert.Equal(
            ["clip-000000.wav", "clip-000001.wav"],
            resaved.ClipFiles.Select(Path.GetFileName).OrderBy(name => name));
    }

    private static List<string> FlagValues(IReadOnlyList<string> arguments, string flag)
    {
        var values = new List<string>();
        for (int index = 0; index + 1 < arguments.Count; index++)
        {
            if (arguments[index] == flag)
                values.Add(arguments[index + 1]);
        }
        return values;
    }

    private static string ArgumentAfter(IReadOnlyList<string> arguments, string flag) =>
        FlagValues(arguments, flag).Single();

    private static int CountOf(string text, string part)
    {
        int count = 0;
        for (int index = text.IndexOf(part, StringComparison.Ordinal); index >= 0;
             index = text.IndexOf(part, index + part.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    private static IEnumerable<string> FilterNames(string graph)
    {
        foreach (string link in graph.Split(','))
        {
            string head = link.Split('=')[0].Split(':')[0].Trim();
            if (Regex.IsMatch(head, "^[A-Za-z][A-Za-z0-9_]*$"))
                yield return head;
        }
    }

    private sealed record RecordedCall(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory);

    private sealed class RecordingRunner(string measureJson)
    {
        public readonly List<RecordedCall> Calls = new();

        public bool FailEncodes { get; set; }

        /// <summary>The real scan stream: FFmpeg's INFO lines around loudnorm's JSON object.</summary>
        public string MeasureOutput { get; set; } = MeasureNoise + measureJson + "\n" + MeasureTail;

        public List<RecordedCall> Measures =>
            Calls.Where(call => call.Arguments.Any(argument => argument.Contains("loudnorm=print_format=json", StringComparison.Ordinal))).ToList();

        public List<RecordedCall> Encodes =>
            Calls.Where(call => call.Arguments.Contains("-af") && call.Arguments.Contains("pcm_s16le")).ToList();

        public List<RecordedCall> Assemblies =>
            Calls.Where(call => call.Arguments.Contains("-filter_complex")).ToList();

        public ToolRunResult Run(
            string executable,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan deadline,
            CancellationToken cancellation)
        {
            Calls.Add(new RecordedCall(executable, arguments.ToArray(), workingDirectory));
            if (arguments.Any(argument => argument.Contains("loudnorm=print_format=json", StringComparison.Ordinal)))
                return new ToolRunResult(0, "", MeasureOutput);
            if (FailEncodes)
                return new ToolRunResult(1, "", "mock ffmpeg could not encode the clip");
            string destination = arguments[^1];
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, [1, 2, 3, 4]);
            return new ToolRunResult(0, "", "");
        }
    }

    private sealed class Fixture
    {
        private Fixture(string area, string source, FfmpegTools tools, RecordingRunner runner)
        {
            Area = area;
            Source = source;
            Tools = tools;
            Runner = runner;
        }

        public string Area { get; }

        public string Source { get; }

        public FfmpegTools Tools { get; }

        public RecordingRunner Runner { get; }

        public string FfmpegPath => Tools.FfmpegPath;

        public static Fixture Create(string area)
        {
            string source = Path.Combine(area, "chapter.mp3");
            File.WriteAllText(source, "fake chapter audio");
            string ffmpeg = Path.Combine(area, "ffmpeg.exe");
            string ffprobe = Path.Combine(area, "ffprobe.exe");
            File.WriteAllBytes(ffmpeg, [9]);
            File.WriteAllBytes(ffprobe, [9]);
            return new Fixture(area, source, new FfmpegTools(ffmpeg, ffprobe), new RecordingRunner(MeasureJson));
        }

        public static List<VoicePackageClip> Clips() =>
        [
            new VoicePackageClip(
                0, 0, 5.3, "hello world, this is the golden clip.", true,
                [
                    new VoicePiece("001", 0.0, 2.5, "hello world,"),
                    new VoicePiece("001", 2.8, 5.3, "this is the golden clip."),
                ]),
            new VoicePackageClip(
                1, 6.0, 5.7, "the second clip carries on here.", false,
                [
                    new VoicePiece("001", 6.0, 8.7, "the second clip"),
                    new VoicePiece("001", 9.2, 11.9, "carries on here."),
                ]),
            new VoicePackageClip(
                2, 12.2, 5.5, "the third clip ends the set.", false,
                [new VoicePiece("001", 12.2, 17.7, "the third clip ends the set.")]),
        ];

        public VoicePackageRequest Request(string name, string note) =>
            new(Source, Clips(), name, VoiceGender.Female, VoiceAccent.Us, note, "edge", Area);
    }
}
