using System.Text.Json;
using StoneText.App.OmniVoice;
using StoneText.App.Phonon;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Tests.Phonon;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The provider seam for local OmniVoice synthesis. Everything the provider can decide without a
/// worker it decides first: a foreign voice, non-default settings, blank or oversized text, a
/// missing staged asset, a missing CUDA device, and a voice the catalog does not hold are all
/// rejected before a worker starts. The resident worker is proved through the pinned embeddable
/// interpreter and a stdlib fixture that writes a real 24 kHz mono WAV and can fail once for a
/// text marker.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class OmniVoiceProviderTests
{
    [Fact]
    public void Describe_reports_a_local_cuda_provider_with_the_default_worker_count_and_policy()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-describe");

        using var provider = new OmniVoiceProvider(fixture.Options());
        TtsProviderDescription description = provider.Describe();

        Assert.Equal("omnivoice", description.ProviderId);
        Assert.False(description.OnlineRequired);
        Assert.Equal(600, description.ChunkLimitCharacters);
        Assert.Equal("wav", description.NativeFormat.Container);
        Assert.Equal(24000, description.NativeFormat.SampleRateHz);
        Assert.Equal(1, description.NativeFormat.Channels);
        Assert.Equal(16, description.NativeFormat.BitsPerSample);
        Assert.Null(description.NativeFormat.TargetBitrateBps);
        Assert.Equal("cuda", description.Device);
        Assert.Equal(OmniVoiceFixture.RuntimeRevision, description.RuntimeRevision);
        Assert.Equal(2, description.UsableConcurrency);
        Assert.Equal(["rate", "speed"], description.SupportedControls);
        Assert.True(description.Available);
        Assert.Null(description.AvailabilityReason);
        Assert.Equal(new TtsProviderPolicy(true, true, false), description.Policy);
    }

    [Fact]
    public void Describe_reports_the_configured_worker_count()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-describe-workers");

        using var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 3 });
        TtsProviderDescription description = provider.Describe();

        Assert.Equal(3, description.UsableConcurrency);
    }

    [Fact]
    public async Task Two_concurrent_chunks_run_on_separate_resident_workers()
    {
        // The delay holds the first request inside its worker, so a pool that serialized the two
        // chunks would answer them from one process and the log would carry one pid.
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-concurrent", delayMs: 400);

        using var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 2 });
        using var start = new ManualResetEventSlim(initialState: false);
        // Each request needs its own thread: a queued pool work item could start after the first
        // request finished and then reuse its idle worker.
        Task<TtsSynthesisResult> first = Task.Factory.StartNew(
            () => Chunk(provider, fixture, "first", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Task<TtsSynthesisResult> second = Task.Factory.StartNew(
            () => Chunk(provider, fixture, "second", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        start.Set();

        TtsSynthesisResult[] results = await Task.WhenAll(first, second);

        Assert.All(results, result => Assert.Equal(0.1, result.DurationSeconds, 9));
        int[] pids =
        [
            .. fixture.LogEntries()
                .Where(entry => entry.Event == "request")
                .Select(entry => entry.Pid)
                .Distinct(),
        ];
        Assert.Equal(2, pids.Length);
    }

    [Fact]
    public void Release_workers_disposes_the_worker_and_the_next_request_starts_a_fresh_one()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-release");

        using var provider = new OmniVoiceProvider(fixture.Options());
        Chunk(provider, fixture, "first");
        int firstPid = RequestPid(fixture, 0);
        provider.ReleaseWorkers();
        Chunk(provider, fixture, "second");
        int secondPid = RequestPid(fixture, 1);

        Assert.NotEqual(firstPid, secondPid);
        provider.ReleaseWorkers();
    }

    [Fact]
    public async Task Cancelling_a_slow_request_interrupts_the_worker_and_the_next_request_reuses_the_same_process()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-cancel", delayMs: 600);
        using var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 1 });
        using var cancellation = new CancellationTokenSource();
        string destination = fixture.Destination("cancelled");
        Task<TtsSynthesisResult> request = Task.Factory.StartNew(
            () => provider.Synthesize(
                new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Slow.", destination),
                TtsSynthesisSettings.Default,
                cancellation.Token),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        WaitForLoggedRequests(fixture, 1);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.False(File.Exists(destination));

        TtsSynthesisResult next = Chunk(provider, fixture, "after-cancel");

        Assert.Equal(0.1, next.DurationSeconds, 9);
        OmniVoiceFixtureLogEntry[] entries = [.. fixture.LogEntries()];
        Assert.Equal(
            ["request", "cancelled", "request", "done"],
            entries.Select(entry => entry.Event).ToArray());
        Assert.Single(entries.Select(entry => entry.Pid).Distinct());
    }

    [Fact]
    public void Idle_timeout_retires_the_idle_worker_process_on_its_timer()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-idle");
        using var provider = new OmniVoiceProvider(
            fixture.Options() with { IdleTimeout = TimeSpan.FromMilliseconds(150), WorkerCount = 1 });
        Chunk(provider, fixture, "first");
        int firstPid = RequestPid(fixture, 0);

        Assert.True(
            SpinWait.SpinUntil(() => !ProcessObservation.ProcessAlive(firstPid), TimeSpan.FromSeconds(5)),
            "the idle worker process did not retire after its idle timeout");
        TtsSynthesisResult second = Chunk(provider, fixture, "second");

        Assert.Equal(0.1, second.DurationSeconds, 9);
        Assert.NotEqual(firstPid, RequestPid(fixture, 1));
    }

    [Fact]
    public async Task A_busy_resident_worker_survives_release_workers_and_is_replaced_after_the_request()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-release-busy", delayMs: 600);
        using var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 1 });
        Task<TtsSynthesisResult> busy = Task.Factory.StartNew(
            () => Chunk(provider, fixture, "first"),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        WaitForLoggedRequests(fixture, 1);

        provider.ReleaseWorkers();
        TtsSynthesisResult first = await busy;
        TtsSynthesisResult second = Chunk(provider, fixture, "second");

        Assert.Equal(0.1, first.DurationSeconds, 9);
        Assert.Equal(0.1, second.DurationSeconds, 9);
        Assert.NotEqual(RequestPid(fixture, 0), RequestPid(fixture, 1));
        Assert.Equal(
            ["request", "done", "request", "done"],
            fixture.LogEntries().Select(entry => entry.Event).ToArray());
    }

    [Fact]
    public async Task Dispose_while_a_worker_is_busy_and_another_request_waits_is_cancellation_safe()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-dispose-busy", delayMs: 1000);
        var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 1 });
        Task<TtsSynthesisResult> busy = Task.Factory.StartNew(
            () => Chunk(provider, fixture, "first"),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        WaitForLoggedRequests(fixture, 1);
        using var waitingCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Task<TtsSynthesisResult> waiting = Task.Factory.StartNew(
            () => provider.Synthesize(
                new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Second.", fixture.Destination("second")),
                TtsSynthesisSettings.Default,
                waitingCancellation.Token),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Thread.Sleep(100);

        provider.Dispose();
        provider.Dispose();
        Exception? busyFailure = null;
        TtsSynthesisResult? first = null;
        try
        {
            first = await busy;
        }
        catch (Exception failure)
        {
            busyFailure = failure;
        }
        OperationCanceledException waitFailure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        Assert.Null(busyFailure);
        Assert.NotNull(first);
        Assert.Equal(0.1, first.DurationSeconds, 9);
        Assert.IsNotType<ObjectDisposedException>(waitFailure);
    }

    [Fact]
    public void Describe_names_the_missing_interpreter_with_its_path()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-missing-python");
        string python = Path.Combine(fixture.Root, "runtime", "python.exe");

        using var provider = new OmniVoiceProvider(fixture.Options() with { PythonExecutable = python });
        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains(python, description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_names_the_missing_worker_script_with_its_path()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-missing-worker");
        string script = Path.Combine(fixture.Root, "workers", "worker.py");

        using var provider = new OmniVoiceProvider(fixture.Options() with { WorkerScript = script });
        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains(script, description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_names_the_missing_catalog_with_its_path()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-missing-catalog");
        string catalog = Path.Combine(fixture.Root, "missing-catalog.jsonl");

        using var provider = new OmniVoiceProvider(fixture.Options() with { CatalogPath = catalog });
        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains(catalog, description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unpublished_model_revision_is_a_named_reason()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-missing-revision");

        using var provider = new OmniVoiceProvider(fixture.Options() with { ModelRevision = null });
        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("model revision is unpublished", description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_names_a_snapshot_missing_its_config_before_its_weights()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-missing-config", stageModel: false);

        using var provider = new OmniVoiceProvider(fixture.Options());
        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("config.json", description.AvailabilityReason, StringComparison.Ordinal);
        Assert.Contains(fixture.SnapshotDirectory, description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_names_a_snapshot_missing_its_weights()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-missing-weights");
        string weights = Path.Combine(fixture.SnapshotDirectory, "model.safetensors");
        File.Delete(weights);

        using var provider = new OmniVoiceProvider(fixture.Options());
        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains(weights, description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reported_capability_without_a_floor_is_available_and_the_probe_runs_once()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-capability-7-5");
        var probe = new ScriptedCapabilityProbe(
            new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.Reported, new Version(7, 5), ""));

        using var provider = new OmniVoiceProvider(fixture.Options() with { CapabilityProbe = probe });

        Assert.True(provider.Describe().Available);
        Assert.True(provider.Describe().Available);
        Assert.Equal(1, probe.Calls);
    }

    [Theory]
    [InlineData(nameof(ComputeCapabilityProbeStatus.Missing), "")]
    [InlineData(nameof(ComputeCapabilityProbeStatus.Failed), "nvidia-smi exited 9")]
    [InlineData(nameof(ComputeCapabilityProbeStatus.TimedOut), "")]
    [InlineData(nameof(ComputeCapabilityProbeStatus.NoValue), "")]
    [InlineData(nameof(ComputeCapabilityProbeStatus.Malformed), "capability 'banana'")]
    public void Every_probe_outcome_other_than_reported_is_unavailable(
        string statusName, string evidence)
    {
        ComputeCapabilityProbeStatus status = Enum.Parse<ComputeCapabilityProbeStatus>(statusName);
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage($"omnivoice-probe-{status}");
        var probe = new ScriptedCapabilityProbe(
            new ComputeCapabilityProbeResult(status, null, evidence));

        using var provider = new OmniVoiceProvider(fixture.Options() with { CapabilityProbe = probe });
        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("no usable CUDA device", description.AvailabilityReason, StringComparison.Ordinal);
        if (status is ComputeCapabilityProbeStatus.Failed or ComputeCapabilityProbeStatus.Malformed)
            Assert.Contains(evidence, description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_cuda_device_the_catalog_and_synthesis_fail_by_name()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage(
            "omnivoice-no-cuda",
            failMarker: null);
        var probe = new ScriptedCapabilityProbe(
            new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.Missing, null, ""));

        using var provider = new OmniVoiceProvider(fixture.Options() with { CapabilityProbe = probe });

        TtsFailedException catalog = Assert.Throws<TtsFailedException>(
            () => provider.Catalog(CancellationToken.None));
        TtsFailedException synthesis = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello.", fixture.Destination("cuda")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, catalog.Category);
        Assert.Equal(TtsFailureCategory.ProviderUnavailable, synthesis.Category);
        Assert.Contains("no usable CUDA device", synthesis.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_voice_id_is_unusable_before_any_worker_starts()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-unknown-voice");

        using var provider = new OmniVoiceProvider(fixture.Options());

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(Voice("ghost"), "Hello.", fixture.Destination("ghost")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.VoiceUnusable, failure.Category);
        Assert.Contains("ghost", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.LogPath), "a worker ran even though the voice was never in the catalog");
    }

    [Fact]
    public void A_real_chunk_is_measured_and_the_resident_process_serves_the_next_one()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-chunk");

        using var provider = new OmniVoiceProvider(fixture.Options());
        TtsSynthesisResult first = provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello there.", fixture.Destination("one")),
            TtsSynthesisSettings.Default,
            CancellationToken.None);
        TtsSynthesisResult second = provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Again.", fixture.Destination("two")),
            TtsSynthesisSettings.Default,
            CancellationToken.None);

        // The fixture writes 2,400 sample frames at 24 kHz, so the measured duration is the file's.
        Assert.Equal(0.1, first.DurationSeconds, 9);
        Assert.Equal(0.1, second.DurationSeconds, 9);
        Assert.Equal(OmniVoiceProvider.NativeFormat, first.Format);
        Assert.Equal(
            0.1,
            ConversionTestSupport.MeasuredDuration(first.OutputPath, OmniVoiceProvider.NativeFormat),
            9);

        OmniVoiceFixtureLogEntry[] entries = [.. fixture.LogEntries()];
        Assert.Equal(["request", "done", "request", "done"], entries.Select(entry => entry.Event).ToArray());
        Assert.Single(entries.Select(entry => entry.Pid).Distinct());
        Assert.All(
            entries.Where(entry => entry.Event == "request"),
            entry => Assert.Equal("female, low pitch, british accent", entry.Instruct));
        Assert.Equal(
            ["Hello there.", "Again."],
            entries.Where(entry => entry.Event == "request").Select(entry => entry.Text!).ToArray());
        // The provider pinned the staged model home and offline mode into the child, and left the
        // caller's own TEMP in place.
        Assert.All(entries, entry =>
        {
            Assert.Equal(fixture.ModelHome, entry.HfHome);
            Assert.Equal("1", entry.HfHubOffline);
            Assert.Equal("1", entry.TransformersOffline);
            Assert.Equal(OmniVoiceFixture.ModelRevision, entry.OmnivoiceRevision);
            Assert.Equal(fixture.TempDirectory, entry.Temp);
        });
    }

    [Fact]
    public void An_expired_resident_worker_is_replaced_and_the_next_chunk_uses_a_new_process()
    {
        // A zero lifetime expires the worker at the end of its own request, so the replacement is
        // proved without a wall-clock wait.
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-expiry");

        using var provider = new OmniVoiceProvider(
            fixture.Options() with { WorkerLifetime = TimeSpan.Zero });
        TtsSynthesisResult first = Chunk(provider, fixture, "first");
        TtsSynthesisResult second = Chunk(provider, fixture, "second");

        Assert.Equal(0.1, first.DurationSeconds, 9);
        Assert.Equal(0.1, second.DurationSeconds, 9);
        Assert.Equal(
            ["request", "done", "request", "done"],
            fixture.LogEntries().Select(entry => entry.Event).ToArray());
        Assert.NotEqual(RequestPid(fixture, 0), RequestPid(fixture, 1));
    }

    [Fact]
    public void Availability_is_checked_again_on_every_synthesis()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-recheck");
        string weights = Path.Combine(fixture.SnapshotDirectory, "model.safetensors");

        using var provider = new OmniVoiceProvider(fixture.Options());
        Assert.True(provider.Describe().Available);
        File.Delete(weights);

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello.", fixture.Destination("recheck")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains(weights, failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.LogPath), "a worker ran even though the runtime disappeared");
    }

    [Fact]
    public void A_worker_failure_is_typed_and_the_same_process_serves_the_retry()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-fail-once", failMarker: "Hello there.");

        using var provider = new OmniVoiceProvider(fixture.Options());

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello there.", fixture.Destination("failed")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));
        TtsSynthesisResult retried = provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello there.", fixture.Destination("retried")),
            TtsSynthesisSettings.Default,
            CancellationToken.None);

        Assert.Equal(TtsFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(TtsFailureCategory.Synthesis, failure.Category);
        Assert.Equal(0.1, retried.DurationSeconds, 9);
        Assert.Equal(
            ["request", "failed", "request", "done"],
            fixture.LogEntries().Select(entry => entry.Event).ToArray());
        Assert.Single(fixture.LogEntries().Select(entry => entry.Pid).Distinct());
    }

    [Fact]
    public void Non_default_settings_blank_text_and_oversized_text_are_invalid_requests()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-invalid");

        using var provider = new OmniVoiceProvider(fixture.Options());

        TtsFailedException settings = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello.", fixture.Destination("settings")),
            TtsSynthesisSettings.Default with { Volume = "+10%" },
            CancellationToken.None));
        TtsFailedException blank = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "   ", fixture.Destination("blank")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));
        TtsFailedException oversized = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(
                Voice(OmniVoiceFixture.Elowen),
                new string('a', OmniVoiceProvider.ChunkLimitCharacters + 1),
                fixture.Destination("long")),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, settings.Category);
        Assert.Equal(TtsFailureCategory.InvalidRequest, blank.Category);
        Assert.Equal(TtsFailureCategory.InvalidRequest, oversized.Category);
        Assert.False(File.Exists(fixture.LogPath), "a worker ran even though the request was invalid");
    }

    [Fact]
    public void A_file_the_declared_format_does_not_describe_is_a_local_output_failure()
    {
        string destination = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-garbage"), "chunk.wav");
        File.WriteAllText(destination, "this is not a RIFF file");

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceProvider.Complete(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello.", destination), destination));

        Assert.Equal(TtsFailureCategory.LocalOutput, failure.Category);
    }

    [Fact]
    public void A_well_formed_wav_holding_no_samples_is_a_synthesis_failure()
    {
        string destination = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-empty"), "chunk.wav");
        File.WriteAllBytes(destination, ConversionTestSupport.WavFrames(0));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceProvider.Complete(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello.", destination), destination));

        Assert.Equal(TtsFailureCategory.Synthesis, failure.Category);
    }

    [Fact]
    public void Consecutive_custom_voice_draws_use_different_reference_clips()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-clip-rotation");
        string area = Path.Combine(fixture.Root, "voices");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "voice.json"), """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator"
            }
            """);
        foreach (string stem in new[] { "clip-000001", "clip-000002" })
        {
            File.WriteAllBytes(
                Path.Combine(folder, stem + ".wav"), ConversionTestSupport.WavFrames(240));
            File.WriteAllText(Path.Combine(folder, stem + ".txt"), "Hello.");
        }

        using var provider = new OmniVoiceProvider(
            fixture.Options() with { CustomVoiceAreaRoot = area });
        var voice = new VoiceReference(OmniVoiceProvider.ProviderId, "narrator");

        Assert.True(provider.TryDrawReferenceClip(voice, out string first, out _));
        Assert.True(provider.TryDrawReferenceClip(voice, out string second, out _));

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Synthesis_reuses_the_parsed_catalog_without_rereading_an_unchanged_file()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-catalog-cache");
        using var provider = new OmniVoiceProvider(fixture.Options());

        TtsSynthesisResult first = Chunk(provider, fixture, "first");
        Assert.Equal(0.1, first.DurationSeconds, 9);

        TtsSynthesisResult second;
        using (new FileStream(fixture.CatalogPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            second = Chunk(provider, fixture, "second");
        }

        Assert.Equal(0.1, second.DurationSeconds, 9);
    }

    [Fact]
    public void A_custom_voice_draw_reuses_the_pool_read_until_a_clip_changes()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-clip-cache");
        string area = Path.Combine(fixture.Root, "voices");
        string folder = Path.Combine(area, "narrator");
        Directory.CreateDirectory(folder);
        string metadata = Path.Combine(folder, "voice.json");
        File.WriteAllText(metadata, """
            {
              "schema_version": 2,
              "provider": "omnivoice",
              "name": "Narrator"
            }
            """);
        string audio = Path.Combine(folder, "clip-000001.wav");
        string transcript = Path.ChangeExtension(audio, ".txt");
        File.WriteAllBytes(audio, ConversionTestSupport.WavFrames(240));
        File.WriteAllText(transcript, "First.");

        using var provider = new OmniVoiceProvider(
            fixture.Options() with { CustomVoiceAreaRoot = area });
        var voice = new VoiceReference(OmniVoiceProvider.ProviderId, "narrator");

        Assert.True(provider.TryDrawReferenceClip(voice, out string first, out string firstTranscript));
        Assert.Equal(audio, first);
        Assert.Equal("First.", firstTranscript);

        using (new FileStream(metadata, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.True(provider.TryDrawReferenceClip(voice, out string cached, out string cachedTranscript));
            Assert.Equal(audio, cached);
            Assert.Equal("First.", cachedTranscript);
        }

        File.WriteAllText(transcript, "Edited.");
        File.SetLastWriteTimeUtc(transcript, new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        Assert.True(provider.TryDrawReferenceClip(voice, out string edited, out string editedTranscript));
        Assert.Equal(audio, edited);
        Assert.Equal("Edited.", editedTranscript);
    }

    [Fact]
    public void Protocol_requests_omit_absent_optional_fields_and_serialize_present_ones()
    {
        using JsonDocument designedAbsent = JsonDocument.Parse(
            OmniVoiceProtocol.SynthesizeRequest("id", "stone-elowen", "Hello.", "instruct", "dest.wav"));
        Assert.False(designedAbsent.RootElement.TryGetProperty("anchor_path", out _));
        Assert.False(designedAbsent.RootElement.TryGetProperty("seed", out _));
        Assert.False(designedAbsent.RootElement.TryGetProperty("language", out _));

        using JsonDocument designedPresent = JsonDocument.Parse(
            OmniVoiceProtocol.SynthesizeRequest(
                "id", "stone-elowen", "Hello.", "instruct", "dest.wav", "anchors/stone-elowen.pt", 42, "en"));
        Assert.Equal("anchors/stone-elowen.pt", designedPresent.RootElement.GetProperty("anchor_path").GetString());
        Assert.Equal(42, designedPresent.RootElement.GetProperty("seed").GetInt32());
        Assert.Equal("en", designedPresent.RootElement.GetProperty("language").GetString());

        using JsonDocument customAbsent = JsonDocument.Parse(
            OmniVoiceProtocol.CustomSynthesizeRequest("id", "my-voice", "Hello.", "ref.wav", "Ref.", "dest.wav"));
        Assert.False(customAbsent.RootElement.TryGetProperty("seed", out _));
        Assert.False(customAbsent.RootElement.TryGetProperty("language", out _));
        Assert.False(customAbsent.RootElement.TryGetProperty("anchor_path", out _));

        using JsonDocument customPresent = JsonDocument.Parse(
            OmniVoiceProtocol.CustomSynthesizeRequest(
                "id", "my-voice", "Hello.", "ref.wav", "Ref.", "dest.wav", 7, "fr"));
        Assert.Equal(7, customPresent.RootElement.GetProperty("seed").GetInt32());
        Assert.Equal("fr", customPresent.RootElement.GetProperty("language").GetString());
        Assert.False(customPresent.RootElement.TryGetProperty("anchor_path", out _));
    }

    [Fact]
    public void Designed_voice_sends_anchor_path_language_and_a_deterministic_seed_per_attempt()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-designed-anchor");
        string anchorDirectory = Path.Combine(fixture.Root, "work", "anchors");
        using var provider = new OmniVoiceProvider(fixture.Options());
        VoiceReference voice = Voice(OmniVoiceFixture.Elowen);

        provider.Synthesize(
            new TtsSynthesisRequest(
                voice,
                "First.",
                fixture.Destination("anchor-first"),
                AttemptIndex: 0,
                TextHash: "abc",
                AnchorDirectory: anchorDirectory),
            TtsSynthesisSettings.Default,
            CancellationToken.None);
        provider.Synthesize(
            new TtsSynthesisRequest(
                voice,
                "Second.",
                fixture.Destination("anchor-second"),
                AttemptIndex: 0,
                TextHash: "abc",
                AnchorDirectory: anchorDirectory),
            TtsSynthesisSettings.Default,
            CancellationToken.None);
        provider.ReleaseWorkers();
        provider.Synthesize(
            new TtsSynthesisRequest(
                voice,
                "Third.",
                fixture.Destination("anchor-third"),
                AttemptIndex: 1,
                TextHash: "abc",
                AnchorDirectory: anchorDirectory),
            TtsSynthesisSettings.Default,
            CancellationToken.None);
        provider.Synthesize(
            new TtsSynthesisRequest(
                voice,
                "Fourth.",
                fixture.Destination("anchor-fourth"),
                AttemptIndex: 0,
                TextHash: "abc",
                AnchorDirectory: anchorDirectory,
                Language: "fr"),
            TtsSynthesisSettings.Default,
            CancellationToken.None);

        string anchorPath = Path.Combine(Path.GetFullPath(anchorDirectory), "stone-elowen.pt");
        OmniVoiceFixtureLogEntry[] requests = [.. fixture.LogEntries().Where(entry => entry.Event == "request")];
        Assert.Equal(4, requests.Length);
        Assert.All(requests, entry => Assert.Equal(anchorPath, entry.AnchorPath));
        Assert.Equal(["en", "en", "en", "fr"], requests.Select(entry => entry.Language ?? "").ToArray());
        Assert.True(File.Exists(anchorPath));
        Assert.Equal([false, true, true, true], requests.Select(entry => entry.AnchorExisted!.Value).ToArray());
        int? firstSeed = requests[0].Seed;
        Assert.NotNull(firstSeed);
        Assert.True(firstSeed >= 0);
        Assert.Equal(firstSeed, requests[1].Seed);
        Assert.Equal(firstSeed, requests[3].Seed);
        Assert.NotEqual(firstSeed, requests[2].Seed);
        Assert.NotEqual(
            requests[0].Pid,
            requests[2].Pid);
    }

    [Fact]
    public async Task Concurrent_requests_for_a_missing_designed_voice_anchor_serialize_its_creation()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-anchor-concurrent", delayMs: 400);
        string anchorDirectory = Path.Combine(fixture.Root, "work", "anchors");
        using var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 2 });
        using var start = new ManualResetEventSlim(initialState: false);
        Task<TtsSynthesisResult> first = Task.Factory.StartNew(
            () => SendWithAnchor(provider, fixture, anchorDirectory, "first", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Task<TtsSynthesisResult> second = Task.Factory.StartNew(
            () => SendWithAnchor(provider, fixture, anchorDirectory, "second", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        start.Set();

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));

        string anchorPath = Path.Combine(Path.GetFullPath(anchorDirectory), "stone-elowen.pt");
        Assert.True(File.Exists(anchorPath));
        OmniVoiceFixtureLogEntry[] entries = [.. fixture.LogEntries()];
        Assert.Equal(
            ["request", "done", "request", "done"],
            entries.Select(entry => entry.Event).ToArray());
        OmniVoiceFixtureLogEntry[] requests = [.. entries.Where(entry => entry.Event == "request")];
        Assert.All(requests, entry => Assert.Equal(anchorPath, entry.AnchorPath));
        Assert.All(requests, entry => Assert.Equal("en", entry.Language));
        Assert.Equal([false, true], requests.Select(entry => entry.AnchorExisted!.Value).ToArray());
        Assert.All(requests, entry => Assert.NotNull(entry.Seed));
    }

    [Fact]
    public async Task Concurrent_anchor_requests_with_one_worker_do_not_deadlock()
    {
        OmniVoiceFixture fixture = OmniVoiceFixture.Stage("omnivoice-anchor-single", delayMs: 100);
        string anchorDirectory = Path.Combine(fixture.Root, "work", "anchors");
        using var provider = new OmniVoiceProvider(fixture.Options() with { WorkerCount = 1 });
        using var start = new ManualResetEventSlim(initialState: false);
        Task<TtsSynthesisResult> first = Task.Factory.StartNew(
            () => SendWithAnchor(provider, fixture, anchorDirectory, "first", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Task<TtsSynthesisResult> second = Task.Factory.StartNew(
            () => SendWithAnchor(provider, fixture, anchorDirectory, "second", start),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        start.Set();

        TtsSynthesisResult[] results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.All(results, result => Assert.Equal(0.1, result.DurationSeconds, 9));
        string anchorPath = Path.Combine(Path.GetFullPath(anchorDirectory), "stone-elowen.pt");
        Assert.True(File.Exists(anchorPath));
        OmniVoiceFixtureLogEntry[] requests = [.. fixture.LogEntries().Where(entry => entry.Event == "request")];
        Assert.Equal([false, true], requests.Select(entry => entry.AnchorExisted!.Value).ToArray());
    }

    private static VoiceReference Voice(string voiceId) => new("omnivoice", voiceId);

    private static TtsSynthesisResult SendWithAnchor(
        OmniVoiceProvider provider,
        OmniVoiceFixture fixture,
        string anchorDirectory,
        string name,
        ManualResetEventSlim start)
    {
        start.Wait();
        return provider.Synthesize(
            new TtsSynthesisRequest(
                Voice(OmniVoiceFixture.Elowen),
                "Hello there.",
                fixture.Destination(name),
                AttemptIndex: 0,
                TextHash: "abc",
                AnchorDirectory: anchorDirectory),
            TtsSynthesisSettings.Default,
            CancellationToken.None);
    }

    private static TtsSynthesisResult Chunk(OmniVoiceProvider provider, OmniVoiceFixture fixture, string name) =>
        provider.Synthesize(
            new TtsSynthesisRequest(Voice(OmniVoiceFixture.Elowen), "Hello there.", fixture.Destination(name)),
            TtsSynthesisSettings.Default,
            CancellationToken.None);

    private static TtsSynthesisResult Chunk(
        OmniVoiceProvider provider, OmniVoiceFixture fixture, string name, ManualResetEventSlim start)
    {
        start.Wait();
        return Chunk(provider, fixture, name);
    }

    private static int RequestPid(OmniVoiceFixture fixture, int index) =>
        fixture.LogEntries()
            .Where(entry => entry.Event == "request")
            .ElementAt(index)
            .Pid;

    private static void WaitForLoggedRequests(OmniVoiceFixture fixture, int count)
    {
        bool Ready()
        {
            try
            {
                return fixture.LogEntries().Count(entry => entry.Event == "request") >= count;
            }
            catch (Exception failure) when (failure is IOException or JsonException)
            {
                return false;
            }
        }
        Assert.True(
            SpinWait.SpinUntil(Ready, TimeSpan.FromSeconds(10)),
            $"fixture worker did not log {count} request(s)");
    }
}
