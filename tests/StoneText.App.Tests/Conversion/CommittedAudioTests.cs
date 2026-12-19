using StoneText.App.Audio;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The committed-audio decision at the fresh-decode seam: a fresh chunk whose audio cannot be
/// decoded is a repair, never an accepted chunk, while a recorded claim is never decoded at
/// all and keeps its recorded evidence.
/// </summary>
public sealed class CommittedAudioTests
{
    [Fact]
    public void A_fresh_chunk_that_cannot_be_decoded_is_an_unplayable_repair()
    {
        (string path, CommittedAudioExpectation expectation, CommittedAudioClaim claim) = Arrange("decode-failure");

        CommittedAudioVerdict verdict = CommittedAudio.Verify(
            path, expectation, claim, new ThrowingSampleDecoder(), speakableText: "Hello world");

        CommittedAudioVerdict.Repair repair = Assert.IsType<CommittedAudioVerdict.Repair>(verdict);
        Assert.False(repair.Playable);
        Assert.Null(repair.Facts);
        Assert.Contains("cannot be decoded", repair.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_recorded_chunk_is_never_decoded_and_stays_accepted()
    {
        (string path, CommittedAudioExpectation expectation, SynthesisProviderIdentity section, VoiceReference voice) =
            ArrangeCore("recorded-not-decoded");
        string fingerprint = CommittedAudio.InputFingerprint(
            section.ProviderId,
            voice.VoiceId,
            section.NativeFormat.Profile,
            section.RuntimeRevision,
            expectation.TextSha256);
        var claim = new CommittedAudioClaim(
            voice,
            section.NativeFormat.Profile,
            section.RuntimeRevision,
            DurationSeconds: 1.0,
            Recorded: true,
            RecordedFormat: new RecoveryFormat("wav", 24000, 1, null),
            InputFingerprint: fingerprint,
            RelativeNativePath: ConversionWorkTree.RelativeNativeAudio("chunk-000000", "wav"),
            ContentSha256: AtomicFile.Sha256HexOfFile(path));

        CommittedAudioVerdict verdict = CommittedAudio.Verify(
            path, expectation, claim, new ThrowingSampleDecoder(), speakableText: "Hello world");

        Assert.IsType<CommittedAudioVerdict.Accepted>(verdict);
    }

    [Fact]
    public void A_fresh_clean_chunk_is_accepted_with_its_speaking_rate_exposed()
    {
        (string path, CommittedAudioExpectation expectation, CommittedAudioClaim claim) = Arrange("fresh-clean");

        CommittedAudioVerdict verdict = CommittedAudio.Verify(
            path, expectation, claim, SpeechSampleDecoder.Instance, speakableText: "Hello world");

        CommittedAudioVerdict.Accepted accepted = Assert.IsType<CommittedAudioVerdict.Accepted>(verdict);
        Assert.Equal(0, accepted.Facts.DefectCount);
        Assert.Equal(0.0, accepted.Facts.MaxSeverity);
        Assert.NotNull(accepted.Facts.SpeakingRateCharsPerSecond);
        Assert.InRange(accepted.Facts.SpeakingRateCharsPerSecond!.Value, 9.9, 10.1);
    }

    private static (string Path, CommittedAudioExpectation Expectation, CommittedAudioClaim Claim) Arrange(
        string caseName)
    {
        (string path, CommittedAudioExpectation expectation, SynthesisProviderIdentity section, VoiceReference voice) =
            ArrangeCore(caseName);
        var claim = new CommittedAudioClaim(
            voice,
            section.NativeFormat.Profile,
            section.RuntimeRevision,
            DurationSeconds: 1.0,
            Recorded: false,
            RecordedFormat: null,
            InputFingerprint: null,
            RelativeNativePath: null,
            ContentSha256: null);
        return (path, expectation, claim);
    }

    private static (string Path, CommittedAudioExpectation Expectation, SynthesisProviderIdentity Section, VoiceReference Voice)
        ArrangeCore(string caseName)
    {
        string directory = WorkPaths.NewCaseDirectory(caseName);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "chunk-000000.wav");
        File.WriteAllBytes(path, ConversionTestSupport.WavFrames(24000));
        var voice = new VoiceReference(ScriptedProviderDescriptions.WavProviderId, "voice-narrator");
        var section = new SynthesisProviderIdentity(
            ScriptedProviderDescriptions.WavProviderId,
            ChunkLimitCharacters: 2000,
            ScriptedProviderDescriptions.WavFormat,
            Device: "cpu",
            PackageRevision: "fixture-catalog-1",
            RuntimeRevision: "runtime-1",
            UsableConcurrency: 1,
            SynthesisGroup.Cpu);
        var expectation = new CommittedAudioExpectation(
            "chunk-000000",
            "text-sha",
            voice,
            section,
            FallbackVoice: null,
            FallbackSection: null);
        return (path, expectation, section, voice);
    }

    private sealed class ThrowingSampleDecoder : ISampleDecoder
    {
        public DecodedSamples Decode(string path, CancellationToken cancellation) =>
            throw new SampleDecodingException($"FFmpeg could not decode {Path.GetFileName(path)}.");
    }
}
