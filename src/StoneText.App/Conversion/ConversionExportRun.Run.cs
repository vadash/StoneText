using StoneText.App.Audio;
using StoneText.App.Persistence;
using StoneText.App.Workflow;
using StoneText.App.Workspace;

namespace StoneText.App.Conversion;

/// <summary>
/// Driving one chapter's parts through the encoder, recording each completed part, and recording the one failure that stops new export work.
/// </summary>
internal sealed partial class ConversionExportRun
{
    /// <summary>
    /// Runs the one export entry point: prepares the final folder, seeds the chunks an earlier
    /// attempt committed, exports the ready chapters as the pending stream delivers chunks, and
    /// settles synthesis when that stream ends.
    /// </summary>
    public async Task RunAsync(CommittedChunkFeed feed)
    {
        if (_started)
            throw new InvalidOperationException("The export run may only start once.");
        _started = true;
        try
        {
            Prepare();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordFailure(null, null, ex);
            return;
        }
        SeedCommitted(feed.Seeded);
        CompleteReadiness();
        if (_plan.TotalParts == 0)
            return;

        Task[] workers = Enumerable.Range(0, _concurrency)
            .Select(_ => Task.Run(() => WorkerAsync()))
            .ToArray();
        Task pump = PumpPendingAsync(feed.Pending);
        await Task.WhenAll(workers.Append(pump)).ConfigureAwait(false);
    }

    /// <summary>
    /// Feeds each delivered chunk into readiness and settles synthesis once the pending stream
    /// ends, so a run that is cancelled or fails mid-stream still stops its workers.
    /// </summary>
    private async Task PumpPendingAsync(IAsyncEnumerable<CommittedChunk> pending)
    {
        try
        {
            await foreach (CommittedChunk chunk in pending.ConfigureAwait(false))
                ChunkCommitted(chunk);
        }
        finally
        {
            SettleSynthesis();
        }
    }

    private async Task WorkerAsync()
    {
        while (true)
        {
            PlannedChapter? chapter = null;
            lock (_lock)
            {
                if (_failure is not null)
                    return;
                if (_ready.Count > 0)
                    chapter = _ready.Dequeue();
                else if (_synthesisSettled)
                    return;
            }
            if (chapter is null)
            {
                try
                {
                    await _signal.WaitAsync(_cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }

            try
            {
                ExportChapter(chapter);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ConversionFailedException failure)
            {
                RecordFailure(chapter, null, failure);
                return;
            }
            catch (Exception ex)
            {
                RecordFailure(chapter, null, ex);
                return;
            }
        }
    }

    private void ExportChapter(PlannedChapter chapter)
    {
        foreach (PlannedPart part in _remainingByChapter[chapter.SpineIndex].ToArray())
        {
            _cancellation.ThrowIfCancellationRequested();
            ConversionFailedException? failure = _failure;
            if (failure is not null)
                throw failure;
            if (_completedParts.Contains(part.FileName))
                continue;
            try
            {
                ExportPart(chapter, part);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ConversionFailedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw PartFailure(chapter, part, ex);
            }
        }
    }

    private void ExportPart(PlannedChapter chapter, PlannedPart part)
    {
        var inputs = new List<CommittedChunk>(part.Chunks.Count);
        lock (_lock)
        {
            foreach (SynthesisChunk chunk in part.Chunks)
            {
                if (!_committed.TryGetValue(chunk.Index, out CommittedChunk? committed))
                {
                    throw new ConversionFailedException(
                        ConversionStage.Export,
                        $"Chapter {chapter.SpineIndex} part {part.PartIndex + 1} is missing committed audio for {chunk.ChunkId}.",
                        chapterSpineIndex: chapter.SpineIndex,
                        partFileName: part.FileName);
                }
                inputs.Add(committed);
            }
        }

        OutputPolicy policy = _snapshot.OutputPolicy;
        int[] gaps =
        [
            .. part.Chunks.Select(chunk => policy.GapAfterMs(chunk.Seam)),
        ];
        string folder = IsM4bAac ? _tree.Temp : EnsureBookDirectory();
        if (IsM4bAac)
            Directory.CreateDirectory(folder);
        string destination = PartFilePath(part.FileName);
        string temporary = AtomicFile.TemporarySibling(destination);
        string chain = AudioChainFilter.Build(policy);
        bool twoPass = policy.NormalizeEnabled;
        IReadOnlyList<double> gains = [];
        if (policy.PerChunkLevelingEnabled)
        {
            gains =
            [
                .. inputs.Select(chunk => ChunkLoudness.ComputeGainDb(chunk.ActiveRmsDbfs, chunk.PeakDbfs)),
            ];
        }
        var request = new PartEncodingRequest(
            temporary,
            [.. inputs.Select(chunk => _tree.RecordedNativeAudio(chunk.RelativeNativePath)
                ?? throw new ConversionFailedException(
                    ConversionStage.Export,
                    $"Chapter {chapter.SpineIndex} part {part.PartIndex + 1} records the committed audio of "
                    + $"{chunk.Chunk.ChunkId} outside the conversion's native area, so it cannot be exported.",
                    chapterSpineIndex: chapter.SpineIndex,
                    partFileName: part.FileName))],
            _tree.Temp,
            _snapshot.OutputPolicy.NominalBitrateBps,
            _snapshot.OutputPolicy.CompressionLevel,
            part.FileStem,
            part.TrackNumber)
        {
            GapAfterSourceMs = gaps,
            InputGainDb = gains,
            ChainFilter = chain,
            TwoPassLoudnorm = twoPass,
            LoudnormPreChainFilter = twoPass ? AudioChainFilter.BuildBeforeNormalize(policy) : "",
            LoudnormPostChainFilter = twoPass ? AudioChainFilter.BuildAfterNormalize(policy) : "",
            TargetLoudnessLufs = policy.TargetLoudnessLufs,
            TrimChunkEdges = policy.SilenceRemovalEnabled,
            Album = IsM4bAac ? null : AlbumFor(),
            Artist = IsM4bAac ? null : ArtistFor(),
            ChapterTitle = IsM4bAac ? null : ChapterTitleFor(chapter, part),
            TrackTotal = IsM4bAac ? null : _plan.TotalParts,
            CoverImagePath = IsM4bAac ? null : CoverPathFor(),
            CoverMediaType = IsM4bAac ? null : _snapshot.Book.CoverMediaType,
            Container = policy.Container,
        };
        try
        {
            EncodedPart encoded = _encoder.Encode(request, _cancellation);
            // The encode can outlive the cancellation that stopped the conversion, so its late
            // result must not be moved or recorded.
            _cancellation.ThrowIfCancellationRequested();
            string hash = AtomicFile.Sha256HexOfFile(temporary);
            double totalGapSeconds = gaps.Sum() / 1000.0;
            double sourceDuration = inputs.Sum(input => input.DurationSeconds);
            double memberDuration = sourceDuration + totalGapSeconds;
            double trimAllowance = 0.0;
            if (policy.SilenceRemovalEnabled)
            {
                trimAllowance = inputs.Sum(input =>
                    input.ActiveDurationSeconds is { } active
                        ? Math.Max(
                            0.0,
                            input.DurationSeconds - Math.Min(input.DurationSeconds, active))
                            + CommittedAudio.PerChunkTrimToleranceSeconds
                        : input.DurationSeconds);
                trimAllowance = Math.Min(trimAllowance, sourceDuration);
            }
            CommittedPartExpectation expectation = new(
                part.FileName, memberDuration, inputs.Count, trimAllowance);
            if (CommittedAudio.VerifyPart(
                    encoded,
                    hash,
                    expectation,
                    recorded: null) is CommittedPartVerdict.Repair repair)
            {
                throw new OpusEncodingException(repair.Reason);
            }

            AtomicFile.MoveNew(temporary, destination);
            var entry = new RecoveryPart(
                part.FileName,
                RelativePartPath(part.FileName),
                chapter.ChapterOrdinal,
                chapter.SpineIndex,
                part.PartIndex,
                part.PartCount,
                part.TrackNumber,
                OpusExportPolicy.Identity(_snapshot.OutputPolicy),
                [.. inputs.Select(chunk => new RecoveryPartInput(chunk.Chunk.ChunkId, chunk.Chunk.Index, chunk.ContentSha256))],
                hash,
                new RecoveryPartFormat(
                    _snapshot.OutputPolicy.Container, encoded.Codec, encoded.SampleRateHz, encoded.Channels,
                    _snapshot.OutputPolicy.NominalBitrateBps, _snapshot.OutputPolicy.CompressionLevel),
                encoded.DurationSeconds);
            try
            {
                _recovery.CommitPart(entry);
            }
            catch
            {
                AtomicFile.DeleteQuietly(destination);
                throw;
            }
            MarkPartComplete(part, announce: true);
        }
        finally
        {
            AtomicFile.DeleteQuietly(temporary);
        }
    }

    /// <summary>The frozen book title the encoder writes as the album tag; a book with no declared
    /// title albums under its file stem.</summary>
    private string AlbumFor() => _snapshot.Book.EffectiveAlbum;

    private string? ArtistFor() => _snapshot.Book.EffectiveArtist;

    /// <summary>The human chapter title for one part, naming its part when the chapter split.</summary>
    private static string? ChapterTitleFor(PlannedChapter chapter, PlannedPart part)
    {
        if (string.IsNullOrWhiteSpace(chapter.Title))
            return null;
        string title = chapter.Title.Trim();
        return part.PartCount > 1
            ? $"{title} (Part {part.PartIndex + 1}/{part.PartCount})"
            : title;
    }

    private string? CoverPathFor() => _tree.RecordedCover(_snapshot.Book.CoverImagePath);

    /// <summary>
    /// The player tags a recorded part of this chapter must declare to be reused. An M4B part
    /// carries no player tags, so its expectation names only the container its audio must declare.
    /// </summary>
    private PartTagExpectation TagExpectationFor(PlannedChapter chapter, PlannedPart part) => IsM4bAac
        ? new PartTagExpectation(part.FileStem, part.TrackNumber, Container: OutputPolicy.M4bContainer)
        : new PartTagExpectation(
            ChapterTitleFor(chapter, part) ?? part.FileStem,
            part.TrackNumber,
            AlbumFor(),
            ArtistFor(),
            _plan.TotalParts,
            CoverPathFor() is not null);

    private void RecordFailure(PlannedChapter? chapter, PlannedPart? part, Exception failure)
    {
        ConversionFailedException typed = failure as ConversionFailedException
            ?? new ConversionFailedException(
                ConversionStage.Export,
                (failure is OpusEncodingException or FfmpegUnavailableException or InvalidOutputPolicyException)
                    ? failure.Message
                    : $"The export stopped unexpectedly: {failure.Message}",
                chapterSpineIndex: chapter?.SpineIndex,
                partFileName: part?.FileName);
        if (Interlocked.CompareExchange(ref _failure, typed, null) is not null)
            return;
        // A failed export stops new export work and ends the conversion; synthesis for other
        // chapters is cancelled through the conversion's own token. Completed parts stay.
        _conversionCancellation.Cancel();
        _signal.Release(_concurrency + 1);
    }

    private static ConversionFailedException PartFailure(PlannedChapter chapter, PlannedPart part, Exception failure) =>
        new(
            ConversionStage.Export,
            $"Chapter {chapter.SpineIndex} ({chapter.ChapterOrdinal}) part {part.PartIndex + 1} of {part.PartCount} "
            + $"('{part.FileName}') failed: {failure.Message}",
            chapterSpineIndex: chapter.SpineIndex,
            partFileName: part.FileName);
}
