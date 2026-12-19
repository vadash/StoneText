using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// What the export hands the encoder: one request per planned part holding that part's member
/// sources in the frozen order whatever container each member was written in, the frozen silence
/// after each member, and a part duration that must match what its members and gaps measure — a
/// disagreement fails the export visibly and leaves no part or partial file behind.
/// </summary>
public sealed partial class ExportWorkflowTests
{
    private static readonly int[] ChapterOneChunkGaps = [1200, 200, 200, 200, 200, 1500];

    [Fact]
    public async Task A_part_that_measures_another_duration_than_its_members_fails_and_leaves_no_file()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-duration-mismatch");
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) => ScriptedOpusEncoder.WritePart(request, 100.0),
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: encoder);
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, chapter.SpinePosition == 1);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Export, failure.Stage);
        Assert.Equal("000100.opus", failure.PartFileName);
        Assert.Equal("000100", Assert.Single(encoder.Requests).Title);
        Assert.Contains("000100.opus measures 100 s but its", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("member chunk(s) total", failure.Reason, StringComparison.Ordinal);
        Assert.Contains("was not preserved", failure.Reason, StringComparison.Ordinal);
        Assert.Empty(ConversionTestSupport.PartFiles(ready));
        Assert.Empty(Directory.GetFiles(BookDirectory(ready), "*.tmp"));
    }

    [Fact]
    public async Task A_part_that_overshoots_its_member_sum_past_the_tolerance_fails_and_leaves_no_file()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-duration-over-tolerance");
        var encoder = new ScriptedOpusEncoder
        {
            Handler = (request, _) => ScriptedOpusEncoder.WritePart(
                request,
                request.SourceAudioPaths.Sum(ConversionTestSupport.MeasuredDurationOf)
                    + ScriptedOpusEncoder.GapSecondsOf(request)
                    + CommittedAudio.DurationToleranceSeconds + 0.01),
        };
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: encoder);
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, chapter.SpinePosition == 1);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Export, failure.Stage);
        Assert.Equal("000100.opus", failure.PartFileName);
        Assert.Empty(ConversionTestSupport.PartFiles(ready));
        Assert.Empty(Directory.GetFiles(BookDirectory(ready), "*.tmp"));
    }

    [Fact]
    public async Task A_mixed_container_part_reaches_the_encoder_as_one_source_per_member_in_frozen_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-mixed-containers");
        var encoder = new ScriptedOpusEncoder();
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), 2400),
            ScriptedProviderDescriptions.Wav);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory, Scripted(), extraProviders: [phonon], encoder: encoder);
        ready.Workflow.AssignVoice(ready.Workflow.ReadSnapshot().Cast.Roles.Single(role => role.Kind == CastRoleKind.UnknownSpeaker), new VoiceReference(ScriptedProviderDescriptions.WavProviderId, ReadyBook.UnknownVoice), CastingChoices.None);
        string native = Path.GetFullPath(ready.Tree.Native) + Path.DirectorySeparatorChar;
        encoder.Handler = (request, _) =>
        {
            Assert.All(
                request.SourceAudioPaths,
                path => Assert.StartsWith(native, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            Assert.All(request.SourceAudioPaths, path => Assert.True(File.Exists(path), path));
            return WriteMeasured(request);
        };

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        ExportedPart[] parts = ConversionTestSupport.ExportedParts(ready);
        Assert.Equal(2, parts.Length);
        Assert.Equal(parts.Length, encoder.Requests.Count);
        foreach (ExportedPart part in parts)
        {
            PartEncodingRequest request = Assert.Single(
                encoder.Requests, candidate => candidate.Title == part.FileName[..^".opus".Length]);
            Assert.Equal(
                part.ChunkIds.ToArray(),
                request.SourceAudioPaths.Select(path => Path.GetFileNameWithoutExtension(path)!).ToArray());
        }

        Assert.Contains(
            encoder.Requests,
            request => request.SourceAudioPaths.Any(path => path.EndsWith(".mp3", StringComparison.Ordinal))
                && request.SourceAudioPaths.Any(path => path.EndsWith(".wav", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_chapter_part_requests_the_chapter_gap_after_the_chapters_last_chunk()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-gaps");
        var encoder = new ScriptedOpusEncoder();
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, Scripted(), encoder: encoder);
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, chapter.SpinePosition == 1);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        PartEncodingRequest request = Assert.Single(encoder.Requests);
        Assert.Equal("000100", request.Title);
        // The fixture freezes a heading seam at 1200 ms and four sentence seams at 200 ms each
        // before closing the chapter, so the chapter's last chunk carries the 1500 ms chapter
        // gap instead of no silence.
        Assert.Equal(request.SourceAudioPaths.Count, request.GapAfterSourceMs.Count);
        Assert.Equal(ChapterOneChunkGaps, request.GapAfterSourceMs);
        Assert.True(request.TrimChunkEdges);
        Assert.DoesNotContain("silenceremove", request.ChainFilter, StringComparison.Ordinal);
        Assert.True(request.TwoPassLoudnorm);
        Assert.Equal(-17.0, request.TargetLoudnessLufs);
        Assert.Equal(
            "highpass=f=80,equalizer=f=6000:t=q:w=2.5:g=-1.5,deesser=i=0.25:m=0.4:f=0.5:s=0.4,"
                + "acompressor=threshold=-18dB:ratio=2.2:attack=10:release=180:makeup=2dB",
            request.LoudnormPreChainFilter);
        Assert.Equal("afade=t=in:ss=0:d=0.015", request.LoudnormPostChainFilter);
        Assert.Contains("loudnorm=I=-17:LRA=7:TP=-1.0", request.ChainFilter, StringComparison.Ordinal);
        Assert.DoesNotContain("linear=true", request.ChainFilter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_part_with_normalization_disabled_requests_the_single_pass_chain()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-two-pass-off");
        var encoder = new ScriptedOpusEncoder();
        OutputPolicy policy = ChapterPartPlannerTests.DefaultPolicy() with { NormalizeEnabled = false };
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            Scripted(),
            outputPolicy: policy,
            encoder: encoder);
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, chapter.SpinePosition == 1);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        PartEncodingRequest request = Assert.Single(encoder.Requests);
        Assert.False(request.TwoPassLoudnorm);
        Assert.Equal("", request.LoudnormPreChainFilter);
        Assert.Equal("", request.LoudnormPostChainFilter);
        Assert.DoesNotContain("loudnorm", request.ChainFilter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_leveled_part_requests_one_linear_gain_per_source_from_measured_loudness()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-input-gain");
        var encoder = new ScriptedOpusEncoder();
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            Scripted(),
            encoder: encoder,
            sampleDecoder: new ToneSampleDecoder());
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, chapter.SpinePosition == 1);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        PartEncodingRequest request = Assert.Single(encoder.Requests);
        Assert.Equal(request.SourceAudioPaths.Count, request.InputGainDb.Count);
        Assert.All(request.InputGainDb, gain => Assert.InRange(gain, -5.1, -4.8));
    }

    [Fact]
    public async Task A_part_requests_edge_trimming_only_when_silence_removal_is_enabled()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-edge-trim-off");
        var encoder = new ScriptedOpusEncoder();
        OutputPolicy policy = ChapterPartPlannerTests.DefaultPolicy() with { SilenceRemovalEnabled = false };
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            Scripted(),
            outputPolicy: policy,
            encoder: encoder);
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, chapter.SpinePosition == 1);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        PartEncodingRequest request = Assert.Single(encoder.Requests);
        Assert.False(request.TrimChunkEdges);
        Assert.DoesNotContain("silenceremove", request.ChainFilter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_part_with_leveling_disabled_requests_no_input_gains()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("export-input-gain-off");
        var encoder = new ScriptedOpusEncoder();
        OutputPolicy policy = ChapterPartPlannerTests.DefaultPolicy() with { PerChunkLevelingEnabled = false };
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            Scripted(),
            outputPolicy: policy,
            encoder: encoder,
            sampleDecoder: new ToneSampleDecoder());
        foreach (ChapterInclusion chapter in ready.Workflow.ReadSnapshot().Chapters)
            ready.Workflow.SetChapterIncluded(chapter, chapter.SpinePosition == 1);

        await ready.Workflow.StartConversionAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        PartEncodingRequest request = Assert.Single(encoder.Requests);
        Assert.Empty(request.InputGainDb);
    }

    private sealed class ToneSampleDecoder : ISampleDecoder
    {
        public DecodedSamples Decode(string path, CancellationToken cancellation)
        {
            const int rate = 48000;
            var samples = new short[rate];
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = (short)Math.Round(
                    0.25 * 32767.0 * Math.Sin(2.0 * Math.PI * 1000.0 * index / rate));
            }
            return new DecodedSamples(samples, rate);
        }
    }
}
