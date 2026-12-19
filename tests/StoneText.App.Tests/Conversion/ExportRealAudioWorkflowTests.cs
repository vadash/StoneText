using System.Globalization;
using System.Text.Json;
using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The real export workflow over the bundled FFmpeg: committed 24 kHz native MP3 chunks from the
/// frozen snapshot become inspectable Ogg Opus parts on Windows. Every property asserted here is
/// read back from the produced files with the bundled FFprobe/FFmpeg — container, codec, mono,
/// chapter title, album, track and tracktotal, no inherited source metadata, and a measured duration
/// consistent with the parts' member chunks when the chain is off; a chained part carries the
/// chain's own measured duration instead, because the frozen loudnorm stage pads it — never from
/// the encoder's own claims.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Slow")]
public sealed class ExportRealAudioWorkflowTests
{
    private static readonly string[] PartTags = ["album", "encoder", "title", "track", "tracktotal"];

    [Fact]
    public async Task Real_native_chunks_export_into_probe_verified_ogg_opus_parts_with_numeric_tags()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-real-audio");
        string nativeMp3 = CreateNativeMp3(caseDirectory);
        double chunkDuration = NativeMp3Audio.Measure(nativeMp3, EdgeProvider.NativeFormat).DurationSeconds;
        byte[] nativeBytes = File.ReadAllBytes(nativeMp3);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, nativeBytes);
            return new TtsSynthesisResult(
                request.Voice,
                request.DestinationPath,
                EdgeProvider.NativeFormat,
                chunkDuration);
        });
        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: 1, encoder: encoder);

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await ready.Workflow.StartConversionAsync(
            CancellationToken.None, retained.AtFinalized).WaitAsync(TimeSpan.FromMinutes(3));

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(2, status.TotalParts);
        Assert.Equal(2, status.CompletedParts);
        Assert.False(Directory.Exists(ready.Tree.Root));

        string folder = Path.Combine(ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}");
        Assert.Equal(
            ["000100.opus", "000200.opus"],
            Directory.GetFiles(folder, "*.opus").Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

        using JsonDocument recovery = JsonDocument.Parse(
            File.ReadAllBytes(ConversionWorkTree.Open(retained.CopyRoot).Recovery));
        var chunkDurations = recovery.RootElement.GetProperty("chunks").EnumerateArray()
            .ToDictionary(
                chunk => chunk.GetProperty("chunk_id").GetString()!,
                chunk => chunk.GetProperty("duration_seconds").GetDouble());
        ConversionSnapshot frozen = FrozenSnapshot(ConversionWorkTree.Open(retained.CopyRoot));
        RecoveryPart[] parts = recovery.RootElement.GetProperty("parts")
            .Deserialize<RecoveryPart[]>(ConversionJson.Options)!;

        foreach ((RecoveryPart part, int expectedTrack) in parts.Select((part, index) => (part, index + 1)))
        {
            string path = Path.Combine(folder, part.FileName);
            ProbedPart probed = Probe(path);
            Assert.Equal("ogg", probed.Container);
            Assert.Equal("opus", probed.Codec);
            Assert.Equal(1, probed.Channels);
            Assert.Equal(48000, probed.SampleRate);
            Assert.True(probed.Duration > 0);
            Assert.Equal("Ignored Heading", probed.Title);
            Assert.Equal("Fixture Book", probed.Album);
            Assert.Equal("2", probed.TrackTotal);
            Assert.Equal(expectedTrack.ToString(CultureInfo.InvariantCulture), probed.Track);
            Assert.All(probed.Tags.Keys, key => Assert.Contains(key, PartTags));
            Assert.DoesNotContain(probed.Tags.Keys, key => key.Contains("chapter", StringComparison.OrdinalIgnoreCase));

            double expected = ExpectedPartSeconds(frozen, part, chunkDurations);
            if (AudioChainFilter.Build(frozen.OutputPolicy).Length == 0)
            {
                Assert.InRange(
                    probed.Duration,
                    expected - CommittedAudio.DurationToleranceSeconds,
                    expected + CommittedAudio.DurationToleranceSeconds);
            }
            AssertDecodes(path);
            Assert.Equal(part.DurationSeconds, probed.Duration, 2);
            Assert.Equal(expectedTrack, part.TrackNumber);
            Assert.Equal(
                "ogg_opus/vbr/mono/48000bps/level-7/gap-200-600-1500-heading-1200-scene-2000-role-180/numeric-6-100/chain-111111/level-chunk/lufs--17", part.OutputPolicyIdentity);
            Assert.Equal("opus", part.Format.Codec);
            Assert.Equal(1, part.Format.Channels);
            Assert.Equal(48000, part.Format.NominalBitrateBps);
            Assert.Equal(7, part.Format.CompressionLevel);
        }

        // Native retention before cleanup: the finalized conversion keeps every committed chunk,
        // including the chapters whose parts were already exported. The capture proves it.
        string native = ConversionWorkTree.Open(retained.CopyRoot).Native;
        Assert.Equal(10, Directory.GetFiles(native, "*.mp3").Length);
        Assert.Equal(10, Directory.GetFiles(native, "*.json").Length);
    }

    /// <summary>
    /// The export path over a book whose chunks come from two providers in two containers at once:
    /// the first chapter's part holds MP3 chunks from the Edge-shaped provider and a WAV chunk from
    /// the PCM provider, yet the part still measures the sum of its members and carries the frozen
    /// player tags. The mixed containers are proved from the committed native
    /// audio and the recovery record, not from any command line.
    /// </summary>
    [Fact]
    public async Task Real_chunks_of_both_native_containers_export_into_one_probe_verified_part()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-real-audio-mixed");
        string nativeMp3 = CreateNativeMp3(caseDirectory, seconds: 0.4);
        double mp3Duration = NativeMp3Audio.Measure(nativeMp3, EdgeProvider.NativeFormat).DurationSeconds;
        byte[] mp3Bytes = File.ReadAllBytes(nativeMp3);
        string nativeWav = CreateNativeWav(caseDirectory, seconds: 0.4);
        double wavDuration = NativeWavAudio.Measure(nativeWav, ScriptedProviderDescriptions.WavFormat).DurationSeconds;
        byte[] wavBytes = File.ReadAllBytes(nativeWav);

        var edge = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, mp3Bytes);
            return new TtsSynthesisResult(
                request.Voice, request.DestinationPath, EdgeProvider.NativeFormat, mp3Duration);
        });
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, _, _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
                File.WriteAllBytes(request.DestinationPath, wavBytes);
                return new TtsSynthesisResult(
                    request.Voice, request.DestinationPath, ScriptedProviderDescriptions.WavFormat, wavDuration);
            },
            ScriptedProviderDescriptions.Wav);

        using var encoder = new BundledOpusPartEncoder(FfmpegFixture.Tools);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            edge,
            requestedConcurrency: 1,
            extraProviders: [phonon],
            encoder: encoder);
        CastRole unknownSpeaker = ready.Workflow.ReadSnapshot().Cast.Roles
            .Single(role => role.Kind == CastRoleKind.UnknownSpeaker);
        ready.Workflow.AssignVoice(unknownSpeaker, new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.UnknownVoice), CastingChoices.None);

        using var retained = new WorkTreeCapture(
            ready.Tree.Root, Path.Combine(caseDirectory, "retained-work"));
        await ready.Workflow.StartConversionAsync(
            CancellationToken.None, retained.AtFinalized).WaitAsync(TimeSpan.FromMinutes(3));

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(2, status.TotalParts);
        Assert.Equal(2, status.CompletedParts);
        Assert.False(Directory.Exists(ready.Tree.Root));

        string folder = Path.Combine(ready.DataRoot, "books", $"ready--{ReadyWorkflow.ConversionId}");
        Assert.Equal(
            ["000100.opus", "000200.opus"],
            Directory.GetFiles(folder, "*.opus").Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

        ConversionWorkTree captured = ConversionWorkTree.Open(retained.CopyRoot);
        Assert.True(retained.Captured, "The run never reported finalized, so its work tree was not captured.");
        using JsonDocument recovery = JsonDocument.Parse(File.ReadAllBytes(captured.Recovery));
        RecoveryChunk[] chunks = recovery.RootElement.GetProperty("chunks")
            .Deserialize<RecoveryChunk[]>(ConversionJson.Options)!;
        var chunkDurations = chunks.ToDictionary(chunk => chunk.ChunkId, chunk => chunk.DurationSeconds);
        var chunkContainers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (RecoveryChunk chunk in chunks)
        {
            string? nativeFile = captured.RecordedNativeAudio(chunk.RelativeNativePath);
            Assert.True(
                nativeFile is not null && File.Exists(nativeFile),
                $"{chunk.ChunkId} records {chunk.RelativeNativePath}, which is not a file in the captured tree.");
            chunkContainers[chunk.ChunkId] = Path.GetExtension(nativeFile!);
        }
        RecoveryPart[] parts = recovery.RootElement.GetProperty("parts")
            .Deserialize<RecoveryPart[]>(ConversionJson.Options)!;
        ConversionSnapshot frozen = FrozenSnapshot(captured);

        foreach ((RecoveryPart part, int expectedTrack) in parts.Select((part, index) => (part, index + 1)))
        {
            string path = Path.Combine(folder, part.FileName);
            ProbedPart probed = Probe(path);
            Assert.Equal("ogg", probed.Container);
            Assert.Equal("opus", probed.Codec);
            Assert.Equal(1, probed.Channels);
            Assert.Equal(48000, probed.SampleRate);
            Assert.Equal("Ignored Heading", probed.Title);
            Assert.Equal("Fixture Book", probed.Album);
            Assert.Equal("2", probed.TrackTotal);
            Assert.Equal(expectedTrack.ToString(CultureInfo.InvariantCulture), probed.Track);
            Assert.Equal(expectedTrack, part.TrackNumber);
            Assert.All(probed.Tags.Keys, key => Assert.Contains(key, PartTags));

            double expected = ExpectedPartSeconds(frozen, part, chunkDurations);
            double tolerance = CommittedAudio.DurationToleranceSeconds;
            if (AudioChainFilter.Build(frozen.OutputPolicy).Length == 0)
            {
                Assert.True(
                    Math.Abs(probed.Duration - expected) <= tolerance,
                    $"{part.FileName} measures {probed.Duration:0.###} s but its {part.Inputs.Count} member chunk(s) "
                        + $"total {expected:0.###} s.");
            }
            Assert.Equal(part.DurationSeconds, probed.Duration, 2);
            AssertDecodes(path);
        }

        // Both native containers really were committed, and the first chapter's part — four
        // narration and character chunks from one provider plus one unknown-speaker chunk from the
        // other — names both containers among its members.
        Assert.Contains(".mp3", chunkContainers.Values);
        Assert.Contains(".wav", chunkContainers.Values);
        RecoveryPart mixedPart = parts.Single(part => part.FileName == "000100.opus");
        Assert.Equal(
            [".mp3", ".wav"],
            mixedPart.Inputs
                .Select(input => chunkContainers[input.ChunkId])
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray());

        // The committed native audio really holds both containers, one file per chunk record.
        string native = captured.Native;
        string[] nativeAudio = Directory.GetFiles(native)
            .Where(path => path.EndsWith(".mp3", StringComparison.Ordinal) || path.EndsWith(".wav", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(chunks.Length, nativeAudio.Length);
        Assert.Equal(chunks.Length, Directory.GetFiles(native, "*.json").Length);
        Assert.Empty(Directory.GetFiles(native, "*.tmp"));
        Assert.Contains(nativeAudio, path => path.EndsWith(".mp3", StringComparison.Ordinal));
        Assert.Contains(nativeAudio, path => path.EndsWith(".wav", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_corrupt_real_part_is_re_encoded_on_resume_and_the_book_stays_finalized()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-real-audio-resume");
        string nativeMp3 = CreateNativeMp3(caseDirectory);
        double chunkDuration = NativeMp3Audio.Measure(nativeMp3, EdgeProvider.NativeFormat).DurationSeconds;
        byte[] nativeBytes = File.ReadAllBytes(nativeMp3);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            File.WriteAllBytes(request.DestinationPath, nativeBytes);
            return new TtsSynthesisResult(
                request.Voice,
                request.DestinationPath,
                EdgeProvider.NativeFormat,
                chunkDuration);
        });
        string folderName = BookOutput.FolderName("ready", ReadyWorkflow.ConversionId);
        string booksParent = Path.Combine(caseDirectory, "data", "books");
        string bookFolder = Path.Combine(booksParent, folderName);
        string audioCopy = BookOutput.AudioMetadataPath(booksParent, folderName);
        string parentCopy = BookOutput.ParentMetadataPath(booksParent, folderName);
        // The parent copy path is a directory, so the first run commits every part and then
        // fails at finalization.
        Directory.CreateDirectory(parentCopy);

        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, provider, requestedConcurrency: 1, encoder: new BundledOpusPartEncoder(FfmpegFixture.Tools));

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(3)));

        Assert.Equal(ConversionStage.Finalize, failure.Stage);
        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));

        string first = Path.Combine(bookFolder, "000100.opus");
        string second = Path.Combine(bookFolder, "000200.opus");
        File.WriteAllText(first, "not an opus part");
        string secondHash = ConversionTestSupport.Sha256OfFile(second);
        DateTime secondWritten = File.GetLastWriteTimeUtc(second);
        Directory.Delete(parentCopy);

        BookWorkflow reopened = ReadyWorkflow.Open(
            ready.DataRoot, new FailingCatalogProvider(), encoder: new BundledOpusPartEncoder(FfmpegFixture.Tools));
        await reopened.ResumeConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(3));

        Assert.Equal(ConversionPhase.Completed, reopened.ReadSnapshot().Conversion.Phase);
        Assert.False(Directory.Exists(ready.Tree.Root));
        Assert.Equal(secondHash, ConversionTestSupport.Sha256OfFile(second));
        Assert.Equal(secondWritten, File.GetLastWriteTimeUtc(second));
        ProbedPart repaired = Probe(first);
        Assert.Equal("ogg", repaired.Container);
        Assert.Equal("opus", repaired.Codec);
        AssertDecodes(first);

        byte[] metadata = File.ReadAllBytes(audioCopy);
        using JsonDocument document = JsonDocument.Parse(metadata);
        JsonElement[] parts = document.RootElement.GetProperty("parts").EnumerateArray().ToArray();
        Assert.Equal(
            ["000100.opus", "000200.opus"],
            parts.Select(part => part.GetProperty("file_name").GetString()!).ToArray());
        foreach (JsonElement part in parts)
        {
            string path = Path.Combine(bookFolder, part.GetProperty("file_name").GetString()!);
            ProbedPart probed = Probe(path);
            Assert.Equal("ogg", probed.Container);
            Assert.Equal("opus", probed.Codec);
            Assert.Equal(1, probed.Channels);
            Assert.Equal(48000, probed.SampleRate);
            Assert.Equal(part.GetProperty("duration_seconds").GetDouble(), probed.Duration, 2);
            AssertDecodes(path);
        }
    }

    private static string CreateNativeMp3(string directory, double? seconds = null)
    {
        string destination = Path.Combine(directory, "native-source.mp3");
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-i", FfmpegFixture.FixtureWav,
            "-map_metadata", "-1",
            "-c:a", "libmp3lame", "-b:a", "96k", "-ar", "24000", "-ac", "1",
            "-write_xing", "0", "-write_id3v1", "0", "-id3v2_version", "0",
        };
        if (seconds is { } duration)
        {
            arguments.Add("-t");
            arguments.Add(duration.ToString("0.###", CultureInfo.InvariantCulture));
        }
        arguments.Add(destination);
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath, arguments, directory, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return destination;
    }

    private static string CreateNativeWav(string directory, double? seconds = null)
    {
        string destination = Path.Combine(directory, "native-source.wav");
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-i", FfmpegFixture.FixtureWav,
            "-map_metadata", "-1",
            "-c:a", "pcm_s16le",
        };
        if (seconds is { } duration)
        {
            arguments.Add("-t");
            arguments.Add(duration.ToString("0.###", CultureInfo.InvariantCulture));
        }
        arguments.Add(destination);
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath, arguments, directory, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return destination;
    }

    private static ConversionSnapshot FrozenSnapshot(ConversionWorkTree tree) =>
        JsonSerializer.Deserialize<ConversionSnapshot>(File.ReadAllBytes(tree.Snapshot), ConversionJson.Options)!;

    private static double ExpectedPartSeconds(
        ConversionSnapshot frozen, RecoveryPart part, Dictionary<string, double> chunkDurations)
    {
        var seams = frozen.Chunks.ToDictionary(chunk => chunk.ChunkId, chunk => chunk.Seam);
        return part.Inputs.Sum(input =>
            chunkDurations[input.ChunkId] + GapSeconds(frozen.OutputPolicy, seams[input.ChunkId]));
    }

    private static double GapSeconds(OutputPolicy policy, SeamClass seam) =>
        policy.GapAfterMs(seam) / 1000.0;

    private static ProbedPart Probe(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfprobePath,
            [
                "-hide_banner", "-v", "error",
                "-show_entries", "stream=codec_name,channels,sample_rate,duration:stream_tags",
                "-show_entries", "format=format_name",
                "-of", "json",
                path,
            ],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        using JsonDocument document = JsonDocument.Parse(result.StandardOutput);
        JsonElement root = document.RootElement;
        JsonElement stream = root.GetProperty("streams")[0];
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (stream.TryGetProperty("tags", out JsonElement tagElement))
        {
            foreach (JsonProperty property in tagElement.EnumerateObject())
                tags[property.Name] = property.Value.GetString() ?? "";
        }
        return new ProbedPart(
            root.GetProperty("format").GetProperty("format_name").GetString()!,
            stream.GetProperty("codec_name").GetString()!,
            stream.GetProperty("channels").GetInt32(),
            int.Parse(stream.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture),
            double.Parse(stream.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture),
            tags.TryGetValue("title", out string? title) ? title : null,
            tags.TryGetValue("track", out string? track) ? track : null,
            tags,
            tags.TryGetValue("album", out string? album) ? album : null,
            tags.TryGetValue("tracktotal", out string? trackTotal) ? trackTotal : null);
    }

    private static void AssertDecodes(string path)
    {
        using var process = new ToolProcess();
        ToolRunResult result = process.Run(
            FfmpegFixture.Tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-f", "null", "-"],
            Path.GetDirectoryName(path)!,
            TimeSpan.FromMinutes(1),
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
    }

    private sealed record ProbedPart(
        string Container,
        string Codec,
        int Channels,
        int SampleRate,
        double Duration,
        string? Title,
        string? Track,
        IReadOnlyDictionary<string, string> Tags,
        string? Album = null,
        string? TrackTotal = null);
}
