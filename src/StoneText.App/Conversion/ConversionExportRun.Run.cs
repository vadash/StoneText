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
    public async Task RunAsync()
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
        CompleteReadiness();
        if (_plan.TotalParts == 0)
            return;

        Task[] workers = Enumerable.Range(0, _concurrency)
            .Select(_ => Task.Run(() => WorkerAsync()))
            .ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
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
            foreach (SnapshotChunk chunk in part.Chunks)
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

        string folder = EnsureBookDirectory();
        string destination = Path.Combine(folder, part.FileName);
        string temporary = AtomicFile.TemporarySibling(destination);
        try
        {
            EncodedPart encoded = _encoder.Encode(
                new PartEncodingRequest(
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
                    part.TrackNumber),
                _cancellation);
            // The encode can outlive the cancellation that stopped the conversion, so its late
            // result must not be moved or recorded.
            _cancellation.ThrowIfCancellationRequested();
            AssertDurationConsistent(part, inputs, encoded);
            string hash = AtomicFile.Sha256HexOfFile(temporary);

            AtomicFile.MoveNew(temporary, destination);
            var entry = new RecoveryPart(
                part.FileName,
                BookOutput.RelativeAudioPath(_bookFolderName, part.FileName),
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
            MarkPartComplete(part);
        }
        finally
        {
            AtomicFile.DeleteQuietly(temporary);
        }
    }

    private static void AssertDurationConsistent(PlannedPart part, List<CommittedChunk> inputs, EncodedPart encoded)
    {
        double expected = inputs.Sum(input => input.DurationSeconds);
        if (encoded.DurationSeconds <= 0
            || Math.Abs(encoded.DurationSeconds - expected) > CommittedAudio.DurationToleranceSeconds)
        {
            throw new OpusEncodingException(
                $"Part {part.FileName} measures {encoded.DurationSeconds:0.###} s but its {inputs.Count} member "
                + $"chunk(s) total {expected:0.###} s; the ordered chunk audio was not preserved.");
        }
    }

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
