using StoneText.App.Previews;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using Xunit;

namespace StoneText.App.Tests.Previews;

/// <summary>
/// How one warm-up pass reacts to synthesis failures: a voice the provider rejects alone is
/// skipped while the batch keeps going, reported once by voice and once in one aggregated line,
/// while a provider-level or transport failure still stops the batch and is named once.
/// </summary>
public sealed partial class PreviewWarmupTests
{
    [Fact]
    public async Task A_provider_failure_stops_only_that_provider_names_it_once_and_keeps_what_landed()
    {
        string dataRoot = DataRoot("warmup-failure");
        int calls = 0;
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    throw new TtsFailedException(
                        "The Edge service is unreachable.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.ProviderUnavailable);
                }
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        ScriptedProvider wav = WavProvider();
        TtsProviderRegistry providers = Registry(edge, wav);
        var failures = new List<string>();
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());
        warmup.ProviderFailed += message =>
        {
            lock (failures)
                failures.Add(message);
        };

        warmup.Start(
            Catalog(Aria, Ryan, Sonia, FemaleFallback, MaleFallback, ThirdFallback),
            ["edge", "phonon"],
            Revisions("edge", "phonon"),
            DefaultAccents,
            []);

        await warmup.WaitForIdleAsync();

        // Only the two attempts the lane needed: the third edge item never started.
        Assert.Equal(2, edge.Requests.Count);
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
        Assert.False(File.Exists(EntryPath(dataRoot, edge, Ryan)));
        Assert.False(File.Exists(EntryPath(dataRoot, edge, Sonia)));
        // The other provider ran to the end of its own queue.
        Assert.Equal(3, wav.Requests.Count);
        Assert.True(File.Exists(EntryPath(dataRoot, wav, FemaleFallback)));
        Assert.True(File.Exists(EntryPath(dataRoot, wav, MaleFallback)));
        Assert.True(File.Exists(EntryPath(dataRoot, wav, ThirdFallback)));
        Assert.Equal(6, warmup.Total);
        Assert.Equal(4, warmup.Completed);
        Assert.Equal(
            ["Preview warm-up stopped for edge: The Edge service is unreachable."],
            failures);
    }

    [Fact]
    public async Task A_rejected_voice_is_skipped_reported_once_and_the_lane_keeps_going()
    {
        string dataRoot = DataRoot("warmup-skip");
        int calls = 0;
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    throw new TtsFailedException(
                        "The service rejected the request.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.InvalidRequest);
                }
                return ScriptedProvider.Writing([1, 2, 3, 4], declaredFrames: 10)(request, settings, cancellation);
            },
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        TtsProviderRegistry providers = Registry(edge);
        var providerFailures = new List<string>();
        var voiceFailures = new List<(VoiceReference Voice, string Reason)>();
        var voiceSuccesses = new List<VoiceReference>();
        var skippedLines = new List<string>();
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());
        warmup.ProviderFailed += message =>
        {
            lock (providerFailures)
                providerFailures.Add(message);
        };
        warmup.VoiceFailed += (voice, reason) =>
        {
            lock (voiceFailures)
                voiceFailures.Add((voice, reason));
        };
        warmup.VoiceSucceeded += voice =>
        {
            lock (voiceSuccesses)
                voiceSuccesses.Add(voice);
        };
        warmup.VoicesSkipped += line =>
        {
            lock (skippedLines)
                skippedLines.Add(line);
        };

        warmup.Start(Catalog(Aria, Ryan, Sonia), ["edge"], Revisions("edge"), DefaultAccents, []);

        await warmup.WaitForIdleAsync();

        // The lane asked for every voice, so the rejection of the middle one stopped nothing.
        Assert.Equal([Aria, Ryan, Sonia], edge.Requests.Select(request => request.Voice).ToArray());
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Aria)));
        Assert.False(File.Exists(EntryPath(dataRoot, edge, Ryan)));
        Assert.True(File.Exists(EntryPath(dataRoot, edge, Sonia)));
        Assert.Equal([Aria, Sonia], voiceSuccesses.ToArray());
        (VoiceReference failedVoice, string reason) = Assert.Single(voiceFailures);
        Assert.Equal(Ryan, failedVoice);
        Assert.Equal("The service rejected the request.", reason);
        Assert.Contains(Ryan.VoiceId, Assert.Single(skippedLines));
        Assert.Empty(providerFailures);
        Assert.Equal(2, warmup.Completed);
        Assert.Equal(3, warmup.Total);
        Assert.False(warmup.IsRunning);
    }

    [Fact]
    public async Task A_provider_failure_on_the_first_voice_stops_the_batch_before_the_next_one()
    {
        string dataRoot = DataRoot("warmup-provider-stop");
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (_, _, _) => throw new TtsFailedException(
                "The Edge service is unreachable.",
                TtsFailureKind.WorkerReported,
                TtsFailureCategory.ProviderUnavailable),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        TtsProviderRegistry providers = Registry(edge);
        var providerFailures = new List<string>();
        var skippedLines = new List<string>();
        var voiceFailures = new List<VoiceReference>();
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());
        warmup.ProviderFailed += message =>
        {
            lock (providerFailures)
                providerFailures.Add(message);
        };
        warmup.VoicesSkipped += line =>
        {
            lock (skippedLines)
                skippedLines.Add(line);
        };
        warmup.VoiceFailed += (voice, _) =>
        {
            lock (voiceFailures)
                voiceFailures.Add(voice);
        };

        warmup.Start(Catalog(Aria, Ryan), ["edge"], Revisions("edge"), DefaultAccents, []);

        await warmup.WaitForIdleAsync();

        Assert.Equal([Aria], edge.Requests.Select(request => request.Voice).ToArray());
        Assert.Single(providerFailures);
        Assert.Empty(skippedLines);
        Assert.Empty(voiceFailures);
        Assert.False(File.Exists(EntryPath(dataRoot, edge, Ryan)));
        Assert.Equal(0, warmup.Completed);
        Assert.False(warmup.IsRunning);
    }

    [Fact]
    public async Task A_transport_failure_still_stops_the_batch()
    {
        string dataRoot = DataRoot("warmup-transport-stop");
        ScriptedProvider edge = new(
            EmptyCatalog(),
            (_, _, _) => throw new TtsFailedException("The worker exited.", TtsFailureKind.WorkerExited),
            ScriptedProviderDescriptions.EdgeWithConcurrency(1));
        TtsProviderRegistry providers = Registry(edge);
        var providerFailures = new List<string>();
        var skippedLines = new List<string>();
        PreviewWarmup warmup = Warmup(Store(dataRoot, providers), providers, new PreviewWorkPriority());
        warmup.ProviderFailed += message =>
        {
            lock (providerFailures)
                providerFailures.Add(message);
        };
        warmup.VoicesSkipped += line =>
        {
            lock (skippedLines)
                skippedLines.Add(line);
        };

        warmup.Start(Catalog(Aria, Ryan), ["edge"], Revisions("edge"), DefaultAccents, []);

        await warmup.WaitForIdleAsync();

        Assert.Equal([Aria], edge.Requests.Select(request => request.Voice).ToArray());
        Assert.Single(providerFailures);
        Assert.Empty(skippedLines);
        Assert.Equal(0, warmup.Completed);
        Assert.False(warmup.IsRunning);
    }
}
