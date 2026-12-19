using System.Globalization;
using System.Text.Json;
using Serilog.Events;
using StoneText.App.Audio;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Voice;
using Xunit;

namespace StoneText.App.Tests.Voice;

/// <summary>
/// The voice package writer at its own seam: saved folder identity, kept clips, verbatim
/// transcripts, golden selection, metadata, output shape, cleanup, and refusal outcomes.
/// The recording runner stands in for bundled FFmpeg and enforces its loudness ranges.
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

    private static readonly string[] ForbiddenPolicyTokens =
    [
        "ffmpeg-normalize", "ffmpeg_normalize", "afftdn", "arnndn", "anlmdn",
        "equalizer", "firequalizer", "highshelf", "lowshelf",
        "aecho", "areverb", "adereverb",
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
        Assert.Equal("test-voice", Path.GetFileName(result.PackageDirectory));
        Assert.Equal(Path.Combine(result.PackageDirectory, "voice.json"), result.MetadataPath);
        Assert.Equal(
            [
                "clip-000000.txt", "clip-000000.wav", "clip-000001.txt", "clip-000001.wav",
                "clip-000002.txt", "clip-000002.wav", "voice.json",
            ],
            Directory.GetFiles(result.PackageDirectory).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(
            ["clip-000000.wav", "clip-000001.wav", "clip-000002.wav"],
            result.ClipFiles.Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Null(result.Warning);
        foreach (VoicePackageClip clip in request.KeptClips)
        {
            string sidecar = Path.Combine(result.PackageDirectory, $"clip-{clip.Index:D6}.txt");
            Assert.Equal(clip.Transcript, File.ReadAllText(sidecar));
        }
        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(result.MetadataPath));
        Assert.Equal(2, metadata.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal("edge", metadata.RootElement.GetProperty("provider").GetString());
        Assert.Equal("Test Voice", metadata.RootElement.GetProperty("name").GetString());
        Assert.Equal("female", metadata.RootElement.GetProperty("gender").GetString());
        Assert.Equal("us", metadata.RootElement.GetProperty("accent").GetString());
        Assert.Equal("A note on the voice.", metadata.RootElement.GetProperty("note").GetString());
        Assert.Equal("clip-000000.wav", metadata.RootElement.GetProperty("golden_clip").GetString());
        Assert.Equal(
            ["accent", "gender", "golden_clip", "name", "note", "provider", "schema_version"],
            metadata.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Empty(Directory.GetFiles(result.PackageDirectory, "assembly-*.wav"));
    }


    [Fact]
    public void Save_writes_a_raw_two_letter_accent_into_the_accent_field()
    {
        string area = WorkPaths.NewCaseDirectory("voice-package-accent");
        Fixture fixture = Fixture.Create(area);
        VoicePackageRequest request = fixture.Request("Cherie", "A note.") with { AccentCode = "FR" };

        VoicePackageSaveResult result = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(request, CancellationToken.None);

        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(result.MetadataPath));
        Assert.Equal("FR", metadata.RootElement.GetProperty("accent").GetString());
        Assert.Equal(
            ["accent", "gender", "golden_clip", "name", "note", "provider", "schema_version"],
            metadata.RootElement.EnumerateObject().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void Save_persists_the_starred_golden_clip_filename_in_schema_2_metadata()
    {
        string area = WorkPaths.NewCaseDirectory("voice-package-golden-clip");
        Fixture fixture = Fixture.Create(area);
        VoicePackageRequest request = fixture.Request("Golden Second", "") with
        {
            KeptClips = Fixture.Clips().Select(clip => clip with { IsGolden = clip.Index == 1 }).ToList(),
        };

        VoicePackageSaveResult result = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(request, CancellationToken.None);

        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(result.MetadataPath));
        Assert.Equal(2, metadata.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal("clip-000001.wav", metadata.RootElement.GetProperty("golden_clip").GetString());
    }

    [Fact]
    public void Save_uses_no_eq_denoise_reverb_or_wrapper_tool()
    {
        string area = WorkPaths.NewCaseDirectory("voice-policy");
        Fixture fixture = Fixture.Create(area);

        new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(fixture.Request("Policy Voice", ""), CancellationToken.None);

        Assert.NotEmpty(fixture.Runner.Calls);
        Assert.All(fixture.Runner.Calls, call => Assert.Equal(fixture.FfmpegPath, call.Executable));
        string invocation = string.Join(
            " ",
            fixture.Runner.Calls.SelectMany(call => call.Arguments.Prepend(call.Executable))).ToLowerInvariant();
        foreach (string forbidden in ForbiddenPolicyTokens)
            Assert.DoesNotContain(forbidden, invocation);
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
    public void Quiet_golden_targets_are_clamped_to_the_encoders_accepted_ranges()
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
        fixture.Runner.EnforceLoudnormRanges = true;

        VoicePackageSaveResult result = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
            .Save(fixture.Request("Quiet Voice", ""), CancellationToken.None);

        Assert.Equal(3, result.ClipFiles.Count);
        Assert.All(result.ClipFiles, clip => Assert.True(File.Exists(clip)));
        Assert.True(File.Exists(result.MetadataPath));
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

        IReadOnlyList<LogEvent> degradations = logs.AtLevel(LogEventLevel.Warning)
            .Where(logEvent => logEvent.Properties.ContainsKey("Start"))
            .ToArray();
        Assert.NotEmpty(degradations);
        Assert.DoesNotContain(logs.Events, logEvent => logEvent.Level == LogEventLevel.Error);
        Assert.Equal(3, result.ClipFiles.Count);
        Assert.False(string.IsNullOrWhiteSpace(result.Warning));
        Assert.Contains("loudness", result.Warning, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(result.MetadataPath));
        Assert.All(fixture.Runner.Encodes, encode =>

            Assert.DoesNotContain("loudnorm", FlagValues(encode.Arguments, "-af").Single()));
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
    public void Failed_resave_leaves_existing_package_bytes_untouched_and_no_temp_siblings()
    {
        string area = WorkPaths.NewCaseDirectory("voice-fail-resave");
        Fixture fixture = Fixture.Create(area);
        var writer = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run);
        VoicePackageSaveResult first = writer.Save(fixture.Request("Keep Voice", "old note"), CancellationToken.None);
        Dictionary<string, byte[]> before = Directory.GetFiles(first.PackageDirectory)
            .ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes);
        VoicePackageRequest changed = fixture.Request("Keep Voice", "new note") with
        {
            KeptClips = Fixture.Clips().Select(clip => clip with { Transcript = "changed clip." }).ToList(),
        };
        fixture.Runner.EncodedBytes = [5, 6, 7, 8];
        fixture.Runner.FailEncodeAt = fixture.Runner.EncodeCount + 2;

        Assert.Throws<VoicePackageSaveException>(() => writer.Save(changed, CancellationToken.None));

        Assert.Equal(before.Keys.Order(), Directory.GetFiles(first.PackageDirectory).Select(Path.GetFileName).Order());
        foreach ((string name, byte[] bytes) in before)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(first.PackageDirectory, name)));
        Assert.Equal([first.PackageDirectory], Directory.GetDirectories(area));
    }

    [Fact]
    public void Cancelled_resave_leaves_existing_package_bytes_untouched_and_no_temp_siblings()
    {
        string area = WorkPaths.NewCaseDirectory("voice-cancel-resave");
        Fixture fixture = Fixture.Create(area);
        var writer = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run);
        VoicePackageSaveResult first = writer.Save(fixture.Request("Keep Voice", "old note"), CancellationToken.None);
        Dictionary<string, byte[]> before = Directory.GetFiles(first.PackageDirectory)
            .ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes);
        VoicePackageRequest changed = fixture.Request("Keep Voice", "new note") with
        {
            KeptClips = Fixture.Clips().Select(clip => clip with { Transcript = "changed clip." }).ToList(),
        };
        fixture.Runner.EncodedBytes = [5, 6, 7, 8];
        fixture.Runner.CancelEncodeAt = fixture.Runner.EncodeCount + 2;

        Assert.ThrowsAny<OperationCanceledException>(() => writer.Save(changed, CancellationToken.None));

        Assert.Equal(before.Keys.Order(), Directory.GetFiles(first.PackageDirectory).Select(Path.GetFileName).Order());
        foreach ((string name, byte[] bytes) in before)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(first.PackageDirectory, name)));
        Assert.Equal([first.PackageDirectory], Directory.GetDirectories(area));
    }

    [Fact]
    public void Failed_save_to_a_new_folder_leaves_no_package_or_temp_siblings()
    {
        string area = WorkPaths.NewCaseDirectory("voice-fail-new");
        Fixture fixture = Fixture.Create(area);
        fixture.Runner.FailEncodeAt = 2;

        Assert.Throws<VoicePackageSaveException>(() =>
            new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
                .Save(fixture.Request("New Voice", ""), CancellationToken.None));

        Assert.Empty(Directory.GetDirectories(area));
    }

    [Fact]
    public void Save_with_a_cancelled_token_creates_no_folder_or_runs_a_child()
    {
        string area = WorkPaths.NewCaseDirectory("voice-cancel-token");
        Fixture fixture = Fixture.Create(area);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run)
                .Save(fixture.Request("Cancelled Voice", ""), cancellation.Token));

        Assert.Empty(fixture.Runner.Calls);
        Assert.Empty(Directory.GetDirectories(area));
    }

    [Fact]
    public void Successful_resave_replaces_the_package_and_leaves_no_temp_siblings()
    {
        string area = WorkPaths.NewCaseDirectory("voice-atomic-resave");
        Fixture fixture = Fixture.Create(area);
        var writer = new BundledVoicePackageWriter(fixture.Tools, fixture.Runner.Run);
        VoicePackageSaveResult first = writer.Save(fixture.Request("Swap Voice", "first note"), CancellationToken.None);
        fixture.Runner.EncodedBytes = [5, 6, 7, 8];
        VoicePackageRequest second = fixture.Request("Swap Voice", "second note") with
        {
            KeptClips = Fixture.Clips().Take(2).ToList(),
        };

        VoicePackageSaveResult resaved = writer.Save(second, CancellationToken.None);

        Assert.Equal(first.PackageDirectory, resaved.PackageDirectory);
        Assert.Equal([first.PackageDirectory], Directory.GetDirectories(area));
        Assert.False(File.Exists(Path.Combine(resaved.PackageDirectory, "clip-000002.wav")));
        Assert.False(File.Exists(Path.Combine(resaved.PackageDirectory, "clip-000002.txt")));
        Assert.Equal([5, 6, 7, 8], File.ReadAllBytes(resaved.ClipFiles[0]));
        using JsonDocument metadata = JsonDocument.Parse(File.ReadAllBytes(resaved.MetadataPath));
        Assert.Equal("second note", metadata.RootElement.GetProperty("note").GetString());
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

    private sealed record RecordedCall(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory);

    private sealed class RecordingRunner(string measureJson)
    {
        public readonly List<RecordedCall> Calls = new();

        public bool FailEncodes { get; set; }

        public int FailEncodeAt { get; set; }

        public int CancelEncodeAt { get; set; }

        public byte[] EncodedBytes { get; set; } = [1, 2, 3, 4];

        public int EncodeCount { get; private set; }

        public bool EnforceLoudnormRanges { get; set; }

        /// <summary>The real scan stream: FFmpeg's INFO lines around loudnorm's JSON object.</summary>
        public string MeasureOutput { get; set; } = MeasureNoise + measureJson + "\n" + MeasureTail;

        public List<RecordedCall> Encodes =>
            Calls.Where(call => call.Arguments.Contains("-af")
                && !call.Arguments.Any(argument => argument.Contains("loudnorm=print_format=json", StringComparison.Ordinal))).ToList();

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
            bool encode = arguments.Contains("-af");
            if (encode)
            {
                EncodeCount++;
                if (CancelEncodeAt > 0 && EncodeCount == CancelEncodeAt)
                    throw new OperationCanceledException(cancellation);
                if (FailEncodeAt > 0 && EncodeCount == FailEncodeAt)
                    return new ToolRunResult(1, "", "mock ffmpeg could not encode the clip");
            }
            if (encode && EnforceLoudnormRanges && HasOutOfRangeLoudnormTargets(arguments))
                return new ToolRunResult(1, "", "mock ffmpeg rejected an out-of-range loudnorm target");
            if (encode && FailEncodes)
                return new ToolRunResult(1, "", "mock ffmpeg could not encode the clip");
            string destination = arguments[^1];
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, EncodedBytes);
            return new ToolRunResult(0, "", "");
        }

        private static bool HasOutOfRangeLoudnormTargets(IReadOnlyList<string> arguments)
        {
            foreach (string graph in FlagValues(arguments, "-af"))
            {
                foreach (string filter in graph.Split(','))
                {
                    if (!filter.StartsWith("loudnorm=", StringComparison.Ordinal))
                        continue;
                    foreach (string option in filter["loudnorm=".Length..].Split(':'))
                    {
                        string[] pair = option.Split('=', 2);
                        if (pair.Length != 2)
                            continue;
                        (double Min, double Max)? range = pair[0] switch
                        {
                            "I" => (-70, -5),
                            "TP" => (-9, 0),
                            "LRA" => (1, 50),
                            _ => null,
                        };
                        if (range is { } limits
                            && double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                            && (value < limits.Min || value > limits.Max))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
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
