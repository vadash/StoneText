using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// The one acceptance rule for produced audio, at both scales it exists: a native chunk and an
/// exported chapter part. The synthesis commit and conversion recovery call the chunk decision for
/// a chunk that was just written and a chunk a resume finds on disk, and export prepare and the
/// encoder path call the part decision for a recorded part and a fresh encode. Every caller is
/// judged by the same frozen identity or record, the same derived facts, and the same duration
/// tolerance, so no caller re-measures a rule of its own.
/// </summary>
internal static class CommittedAudio
{
    /// <summary>
    /// The conversion's one duration tolerance. The measured file is the truth: a provider's
    /// declared duration, a recorded part against its own file, and a freshly encoded part against
    /// its member sum all stay acceptable up to this distance. Beyond it the chunk is repaired or
    /// the export fails, so no second duration comparison can disagree with this one.
    /// </summary>
    internal const double DurationToleranceSeconds = 0.05;

    /// <summary>
    /// The extra shortening allowed per member chunk when its silence is trimmed: the two 10 ms
    /// edge micro-fades plus rounding, so the trimmed part still verifies without hiding a missing
    /// chunk.
    /// </summary>
    internal const double PerChunkTrimToleranceSeconds = 0.04;

    /// <summary>
    /// The words that mark a repair as carrying a native pop. The marker is written once, here,
    /// beside the verdict that carries it, so readers match the same words instead of restating
    /// them.
    /// </summary>
    internal const string NativePopMarker = "carries a native pop at";

    /// <summary>Whether a repair reason is the native pop gate's refusal.</summary>
    internal static bool IsNativePopRepair(string reason) =>
        reason.Contains(NativePopMarker, StringComparison.Ordinal);

    /// <summary>
    /// The one chunk input fingerprint formula: the provider, voice, output profile, runtime
    /// revision, and frozen text hash joined with newlines, UTF-8, lowercase hex SHA-256. Commit
    /// and recovery validation both call it so the two can never drift.
    /// </summary>
    internal static string InputFingerprint(
        string providerId, string voiceId, string profile, string runtimeRevision, string textSha256) =>
        AtomicFile.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(string.Join(
            "\n", providerId, voiceId, profile, runtimeRevision, textSha256)));

    /// <summary>
    /// The section the claimed voice uses: the assigned section for the assigned voice, otherwise
    /// the frozen fallback section when the claim names that voice. Null when the claim names
    /// neither voice, or names the fallback one the frozen identity has no section for.
    /// </summary>
    internal static SynthesisProviderIdentity? ResolveSection(
        CommittedAudioExpectation expectation, VoiceReference voice)
    {
        if (voice == expectation.AssignedVoice)
            return expectation.AssignedSection;
        if (expectation.FallbackVoice is { } fallback && voice == fallback)
            return expectation.FallbackSection;
        return null;
    }

    /// <summary>
    /// Decides one native audio file against the frozen expectation. The voice and section resolve
    /// first, because they decide which format the file must be; any disagreement there is a
    /// conflict that stops the conversion. A recorded claim must then carry every fact its record
    /// holds, because a missing fact would otherwise be compared to nothing and the record reused
    /// without evidence. The file itself has to exist, measure as the frozen format with a positive
    /// duration, and still carry the derived fingerprint, the derived relative path, the claimed
    /// content hash, and a duration within tolerance of the declared one. A recorded format must
    /// equal the measured one. Comparing the record with the measured file is the same as comparing
    /// it with the frozen section, because the file has already had to match that section. Anything
    /// else is repairable.
    /// A fresh commit supplies a <paramref name="sampleDecoder"/>, and the decoded audio is then
    /// the last check: the one buffer feeds the native pop scan, the speech loudness measurement,
    /// and the PCM quality gates, so no second decode or process runs. A pop or a quality defect
    /// is a repair the run retries, unless <paramref name="tolerateDefects"/> keeps the best
    /// attempt anyway. A fresh file the decoder cannot read is corrupt audio and a repair too,
    /// never silently accepted. A recorded claim is never scanned, because committed audio a
    /// resume finds is reused as it is and keeps its recorded loudness.
    /// </summary>
    internal static CommittedAudioVerdict Verify(
        string audioPath,
        CommittedAudioExpectation expectation,
        CommittedAudioClaim claim,
        ISampleDecoder? sampleDecoder = null,
        bool tolerateDefects = false,
        string? speakableText = null,
        CancellationToken cancellation = default)
    {
        if (ResolveSection(expectation, claim.Voice) is not { } section)
            return Conflict(expectation.ChunkId, "voice_id", expectation.AssignedVoice.VoiceId, claim.Voice.VoiceId);

        if (!string.Equals(claim.Voice.Provider, section.ProviderId, StringComparison.Ordinal))
            return Conflict(expectation.ChunkId, "provider_id", section.ProviderId, claim.Voice.Provider);
        if (!string.Equals(claim.Profile, section.NativeFormat.Profile, StringComparison.Ordinal))
            return Conflict(expectation.ChunkId, "output_profile", section.NativeFormat.Profile, claim.Profile);
        if (!string.Equals(claim.RuntimeRevision, section.RuntimeRevision, StringComparison.Ordinal))
            return Conflict(expectation.ChunkId, "runtime_revision", section.RuntimeRevision, claim.RuntimeRevision);

        if (claim.Recorded && MissingRecordedEvidence(claim) is { } missing)
        {
            return new CommittedAudioVerdict.Repair(
                $"The committed audio for {expectation.ChunkId} records no {missing}.");
        }

        if (!File.Exists(audioPath))
            return new CommittedAudioVerdict.Repair($"The native audio for {expectation.ChunkId} is missing.");
        NativeAudioInfo? measured = NativeAudio.TryMeasure(audioPath, section.NativeFormat, out string? reason);
        if (measured is null)
        {
            return new CommittedAudioVerdict.Repair(
                reason ?? $"The native audio for {expectation.ChunkId} cannot be measured.");
        }
        if (measured.DurationSeconds <= 0)
            return new CommittedAudioVerdict.Repair($"The audio for {expectation.ChunkId} measures no duration.");
        if (!NativeAudio.MatchesFormat(section.NativeFormat, measured))
            return new CommittedAudioVerdict.Repair(NativeAudio.DescribeFormatMismatch(section.NativeFormat, measured));
        if (claim.RecordedFormat is { } recordedFormat
            && (!string.Equals(recordedFormat.Container, measured.Container, StringComparison.Ordinal)
                || recordedFormat.SampleRateHz != measured.SampleRateHz
                || recordedFormat.Channels != measured.Channels
                || recordedFormat.TargetBitrateBps != measured.TargetBitrateBps))
        {
            return new CommittedAudioVerdict.Repair(
                $"The audio for {expectation.ChunkId} is recorded as "
                + DescribeFormat(
                    recordedFormat.Container,
                    recordedFormat.SampleRateHz,
                    recordedFormat.Channels,
                    recordedFormat.TargetBitrateBps)
                + ", but measures "
                + DescribeFormat(
                    measured.Container, measured.SampleRateHz, measured.Channels, measured.TargetBitrateBps)
                + ".");
        }

        string fingerprint = InputFingerprint(
            section.ProviderId,
            claim.Voice.VoiceId,
            section.NativeFormat.Profile,
            section.RuntimeRevision,
            expectation.TextSha256);
        if (claim.InputFingerprint is { } claimedFingerprint
            && !string.Equals(claimedFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return new CommittedAudioVerdict.Repair(
                $"The committed audio for {expectation.ChunkId} was synthesized from different inputs.");
        }

        string relativePath = ConversionWorkTree.RelativeNativeAudio(
            expectation.ChunkId, section.NativeFormat.Container);
        if (claim.RelativeNativePath is { } claimedPath
            && !string.Equals(claimedPath, relativePath, StringComparison.Ordinal))
        {
            return new CommittedAudioVerdict.Repair(
                $"The committed audio for {expectation.ChunkId} is recorded at '{claimedPath}', "
                + $"not '{relativePath}'.");
        }

        string contentSha256 = AtomicFile.Sha256HexOfFile(audioPath);
        if (claim.ContentSha256 is { } claimedSha256
            && !string.Equals(claimedSha256, contentSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new CommittedAudioVerdict.Repair(
                $"The audio for {expectation.ChunkId} no longer has the recorded content.");
        }

        if (claim.DurationSeconds is { } declared
            && Math.Abs(measured.DurationSeconds - declared) > DurationToleranceSeconds)
        {
            return new CommittedAudioVerdict.Repair(
                $"The audio for {expectation.ChunkId} measures {measured.DurationSeconds:0.###} s, "
                + $"but the provider declared {declared:0.###} s.");
        }

        ChunkLoudnessResult? loudness = null;
        double? speakingRate = null;
        int defectCount = 0;
        double maxSeverity = 0.0;
        ISampleDecoder? decoder = claim.Recorded ? null : sampleDecoder;
        if (decoder is not null)
        {
            DecodedSamples decoded;
            try
            {
                decoded = decoder.Decode(audioPath, cancellation);
            }
            catch (Exception failure) when (failure is SampleDecodingException or OpusEncodingException)
            {
                return new CommittedAudioVerdict.Repair(
                    $"The audio for {expectation.ChunkId} cannot be decoded ({failure.Message}); "
                    + "the chunk is synthesized once more with the same voice.",
                    DefectCount: 1,
                    MaxSeverity: 1.0,
                    Playable: false);
            }

            IReadOnlyList<double> pops = NativePopDetector.Scan(decoded.Samples, decoded.SampleRateHz);
            loudness = ChunkLoudness.Measure(decoded.Samples, decoded.SampleRateHz);
            ChunkAudioQualityReport quality = ChunkAudioQuality.Analyze(
                decoded.Samples, decoded.SampleRateHz, loudness, speakableText, pops);
            speakingRate = quality.SpeakingRateCharsPerSecond;
            defectCount = quality.DefectCount;
            maxSeverity = quality.MaxSeverity;
            var facts = new CommittedAudioFacts(
                measured,
                relativePath,
                contentSha256,
                fingerprint,
                loudness.ActiveRmsDbfs,
                loudness.PeakDbfs,
                loudness.ActiveDurationSeconds,
                speakingRate,
                defectCount,
                maxSeverity);
            if (!tolerateDefects && quality.DefectCount > 0)
            {
                string reasons = string.Join("; ", quality.Defects.Select(defect => defect.Reason));
                return new CommittedAudioVerdict.Repair(
                    $"The audio for {expectation.ChunkId} is rejected for a quality defect: {reasons}; "
                    + "the chunk is synthesized once more with the same voice.",
                    defectCount,
                    maxSeverity,
                    speakingRate,
                    Playable: true,
                    Facts: facts);
            }
        }

        return new CommittedAudioVerdict.Accepted(
            new CommittedAudioFacts(
                measured,
                relativePath,
                contentSha256,
                fingerprint,
                loudness?.ActiveRmsDbfs,
                loudness?.PeakDbfs,
                loudness?.ActiveDurationSeconds,
                speakingRate,
                defectCount,
                maxSeverity));
    }

    /// <summary>
    /// Decides one exported part against what it claims. A recorded part must still carry the
    /// recorded content and measure the recorded codec, sample rate, channels, and duration within
    /// the one tolerance. The recorded container is the output policy's name for the format, not
    /// what the encoder probes, so it is never compared. A freshly encoded part claims nothing
    /// recorded, so it is judged only against its members' total duration: a positive duration no
    /// greater than that total plus the one tolerance, and no smaller than that total minus the
    /// tolerance and the allowed silence-trim shortening, proves the encode kept the ordered chunk
    /// audio. The tolerance absorbs Ogg Opus framing, which adds only a few milliseconds, and the
    /// chain's filter rounding. Per-chunk edge trimming may shorten each member by its measured
    /// non-speech edge duration plus one per-chunk tolerance, so the expectation carries the
    /// summed allowance; every other chain filter keeps the duration inside the one tolerance.
    /// Anything else is repairable.
    /// </summary>
    internal static CommittedPartVerdict VerifyPart(
        EncodedPart measured,
        string contentSha256,
        CommittedPartExpectation expectation,
        CommittedPartClaim? recorded)
    {
        if (recorded is { } claim)
        {
            if (!string.Equals(contentSha256, claim.ContentSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new CommittedPartVerdict.Repair(
                    $"The exported part {expectation.FileName} no longer has the recorded content.");
            }
            if (!string.Equals(measured.Codec, claim.Format.Codec, StringComparison.Ordinal)
                || measured.SampleRateHz != claim.Format.SampleRateHz
                || measured.Channels != claim.Format.Channels)
            {
                return new CommittedPartVerdict.Repair(
                    $"The exported part {expectation.FileName} is recorded as codec '{claim.Format.Codec}', "
                    + $"{claim.Format.SampleRateHz} Hz, {claim.Format.Channels} channel(s), but measures "
                    + $"codec '{measured.Codec}', {measured.SampleRateHz} Hz, {measured.Channels} channel(s).");
            }
            if (Math.Abs(measured.DurationSeconds - claim.DurationSeconds) > DurationToleranceSeconds)
            {
                return new CommittedPartVerdict.Repair(
                    $"The exported part {expectation.FileName} measures {measured.DurationSeconds:0.###} s, "
                    + $"but the record claims {claim.DurationSeconds:0.###} s.");
            }
            return new CommittedPartVerdict.Accepted();
        }

        double memberDuration = expectation.MemberDurationSeconds
            ?? throw new ArgumentException(
                "A freshly encoded part must supply its members' total duration.", nameof(expectation));
        double shorteningAllowance = Math.Max(0, expectation.SilenceTrimAllowanceSeconds);
        double minimum = memberDuration - DurationToleranceSeconds - shorteningAllowance;
        double maximum = memberDuration + DurationToleranceSeconds;
        if (measured.DurationSeconds <= 0
            || measured.DurationSeconds < minimum
            || measured.DurationSeconds > maximum)
        {
            return new CommittedPartVerdict.Repair(
                $"Part {expectation.FileName} measures {measured.DurationSeconds:0.###} s but its "
                + $"{expectation.MemberCount} member chunk(s) total {memberDuration:0.###} s; the ordered chunk "
                + "audio was not preserved.");
        }
        return new CommittedPartVerdict.Accepted();
    }

    private static string? MissingRecordedEvidence(CommittedAudioClaim claim) =>
        claim.InputFingerprint is null ? "input_fingerprint"
        : claim.RelativeNativePath is null ? "relative_native_path"
        : claim.ContentSha256 is null ? "content_sha256"
        : claim.DurationSeconds is null ? "duration_seconds"
        : claim.RecordedFormat is null ? "format"
        : null;

    private static string DescribeFormat(
        string container, int sampleRateHz, int channels, int? targetBitrateBps) =>
        $"{sampleRateHz} Hz, {channels} channel(s), "
        + (targetBitrateBps is { } bitrate ? $"{bitrate} bps" : "no bitrate")
        + $" in the {container} container";

    private static CommittedAudioVerdict.Conflict Conflict(
        string chunkId, string field, string expected, string actual) =>
        new CommittedAudioVerdict.Conflict(
            $"The committed audio for {chunkId} was recorded with {field} '{actual}', but the frozen "
            + $"conversion uses '{expected}'. Restore the original inputs or discard the unfinished conversion.");
}

/// <summary>
/// What the frozen conversion says this chunk's audio must be: its id and frozen text hash, the
/// voice the role was assigned and that provider's section, and the reserved fallback voice with its
/// section when the role has one. The fallback section stays null when the frozen identity holds no
/// section for the reserved provider, because no chunk of this conversion can be voiced with it.
/// </summary>
internal sealed record CommittedAudioExpectation(
    string ChunkId,
    string TextSha256,
    VoiceReference AssignedVoice,
    SynthesisProviderIdentity AssignedSection,
    VoiceReference? FallbackVoice,
    SynthesisProviderIdentity? FallbackSection);

/// <summary>
/// What a committed chunk claims about its own audio. A commit names only the voice, profile,
/// runtime revision, and declared duration it just synthesized with, so it is not recorded and the
/// recorded-evidence fields stay null and are derived instead of compared. A recovery names every
/// fact its record holds, and being recorded makes each of those facts required evidence.
/// </summary>
internal sealed record CommittedAudioClaim(
    VoiceReference Voice,
    string Profile,
    string RuntimeRevision,
    double? DurationSeconds,
    bool Recorded,
    RecoveryFormat? RecordedFormat,
    string? InputFingerprint,
    string? RelativeNativePath,
    string? ContentSha256);

/// <summary>
/// The measured audio and the derived record values an accepted chunk commits with, plus the
/// PCM quality score of the fresh decode: the speaking rate and the defect count and maximum
/// severity the retry loop ranks attempts by. A tolerated defective commit keeps its score.
/// </summary>
internal sealed record CommittedAudioFacts(
    NativeAudioInfo Measured,
    string RelativeNativePath,
    string ContentSha256,
    string InputFingerprint,
    double? ActiveRmsDbfs = null,
    double? PeakDbfs = null,
    double? ActiveDurationSeconds = null,
    double? SpeakingRateCharsPerSecond = null,
    int DefectCount = 0,
    double MaxSeverity = 0.0);

/// <summary>
/// The outcome of one committed-audio decision: accepted with the facts its record needs,
/// repairable with the reason the audio is unusable, or a conflict with the frozen identity that
/// must stop the conversion instead of regenerating under a different audio identity.
/// </summary>
internal abstract record CommittedAudioVerdict
{
    private CommittedAudioVerdict() { }

    internal sealed record Accepted(CommittedAudioFacts Facts) : CommittedAudioVerdict;

    /// <summary>
    /// A repairable verdict. A playable quality or pop defect carries its score and the facts a
    /// tolerated commit needs, so the retry loop can commit the best take without decoding
    /// again. An unplayable decode failure carries <c>Playable=false</c> and no facts, and must
    /// never be committed. Every other repair carries neither score nor facts.
    /// </summary>
    internal sealed record Repair(
        string Reason,
        int DefectCount = 0,
        double MaxSeverity = 0.0,
        double? SpeakingRateCharsPerSecond = null,
        bool Playable = true,
        CommittedAudioFacts? Facts = null) : CommittedAudioVerdict;

    internal sealed record Conflict(string Reason) : CommittedAudioVerdict;
}

/// <summary>
/// What a recorded part claims about its own file: the content it was written with, the format it
/// was probed as, and the duration it was measured at.
/// </summary>
internal sealed record CommittedPartClaim(
    string ContentSha256, RecoveryPartFormat Format, double DurationSeconds);

/// <summary>
/// What an exported part is expected to be. A freshly encoded part supplies its members' total
/// duration and count, which together prove the encode kept the ordered chunk audio, plus the
/// silence-trim allowance that per-chunk edge trimming may legitimately shorten across the
/// members; the total stays null when no such comparison applies. A recorded part supplies only
/// its file name, because its evidence is the record itself.
/// </summary>
internal sealed record CommittedPartExpectation(
    string FileName,
    double? MemberDurationSeconds = null,
    int MemberCount = 0,
    double SilenceTrimAllowanceSeconds = 0);

/// <summary>
/// The outcome of one exported-part decision: accepted for reuse or record, or repairable with the
/// reason the part cannot be kept.
/// </summary>
internal abstract record CommittedPartVerdict
{
    private CommittedPartVerdict() { }

    internal sealed record Accepted : CommittedPartVerdict;

    internal sealed record Repair(string Reason) : CommittedPartVerdict;
}
