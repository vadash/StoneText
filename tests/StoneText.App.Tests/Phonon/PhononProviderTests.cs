using System.Text;
using StoneText.App.Conversion;
using StoneText.App.Persistence;
using StoneText.App.Phonon;
using StoneText.App.ProcessControl;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The provider seam for local Phonon synthesis. Everything the provider can decide without
/// running ptts it decides first: a foreign voice, non-default settings, blank text, oversized
/// text, and a runtime whose executable, weights, or voice asset is absent are all rejected
/// before a child starts, so a rejection here is never a misreported child failure.
/// </summary>
public sealed class PhononProviderTests
{
    [Fact]
    public void Describe_reports_a_local_provider_with_the_planned_capacity()
    {
        PhononProviderOptions options = Options(Runtime());

        TtsProviderDescription description = new PhononProvider(options).Describe();

        Assert.Equal("phonon", description.ProviderId);
        Assert.False(description.OnlineRequired);
        Assert.Equal(2000, description.ChunkLimitCharacters);
        Assert.Equal("wav", description.NativeFormat.Container);
        Assert.Equal(24000, description.NativeFormat.SampleRateHz);
        Assert.Equal(1, description.NativeFormat.Channels);
        Assert.Equal(16, description.NativeFormat.BitsPerSample);
        Assert.Null(description.NativeFormat.TargetBitrateBps);
        Assert.Equal("cpu", description.Device);
        Assert.Equal(options.Variant.Revision, description.RuntimeRevision);
        Assert.Empty(description.SupportedControls);
        Assert.Equal(options.LaunchPlan.ChildCount, description.UsableConcurrency);
        Assert.True(description.Available);
        Assert.Null(description.AvailabilityReason);
        Assert.True(description.Policy.FailureMayBeRetried);
        Assert.True(description.Policy.MayServeAsFallback);
        Assert.False(description.Policy.RequiresFallbackVoices);
    }

    [Fact]
    public async Task A_transient_phonon_synthesis_failure_retries_once_and_never_falls_back()
    {
        TtsProviderDescription description =
            new PhononProvider(Options(Runtime())).Describe();
        int calls = 0;
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new TtsFailedException(
                        "ptts.exe exited with code 1.",
                        TtsFailureKind.WorkerReported,
                        TtsFailureCategory.Synthesis);
                }
                return ScriptedProvider.WavWriting(
                    ConversionTestSupport.WavFrames(2400), declaredSamples: 2400)(
                    request, settings, cancellation);
            },
            description);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory("phonon-transient-retry"),
            phonon,
            requestedConcurrency: 1,
            voiceProvider: PhononProvider.ProviderId);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(0, status.FallbackChunks);
        Assert.Empty(status.FallbackRoles);
        Assert.Equal(11, phonon.Requests.Count);
    }

    [Theory]
    [InlineData(TtsFailureCategory.InvalidRequest)]
    [InlineData(TtsFailureCategory.VoiceUnusable)]
    [InlineData(TtsFailureCategory.LocalOutput)]
    public async Task A_refused_phonon_chunk_is_not_retried_and_never_falls_back(TtsFailureCategory category)
    {
        TtsProviderDescription description =
            new PhononProvider(Options(Runtime())).Describe();
        var phonon = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            (request, settings, cancellation) => throw new TtsFailedException(
                "ptts.exe refused the request.",
                TtsFailureKind.WorkerReported,
                category),
            description);
        ReadyWorkflow ready = ReadyWorkflow.Create(
            WorkPaths.NewCaseDirectory($"phonon-refused-{category}"),
            phonon,
            requestedConcurrency: 1,
            voiceProvider: PhononProvider.ProviderId);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Equal(category, failure.Category);
        Assert.Single(phonon.Requests);
        Assert.Equal(0, ready.Workflow.ReadSnapshot().Conversion.FallbackChunks);
    }

    [Fact]
    public void A_cpu_plan_describes_the_child_count_its_thread_budget_plans()
    {
        ProcessorTopology topology = SixCoreTopology();

        TtsProviderDescription description = new PhononProvider(
            Options(Runtime()) with { LaunchPlan = ChildLaunchPlan.ForSynthesis(topology, cpuThreads: 5) })
            .Describe();

        // Two siblings per core and a five-thread budget fit two whole cores, never a half core.
        Assert.Equal(2, description.UsableConcurrency);
    }

    [Fact]
    public void A_cuda_plan_describes_the_configured_gpu_request_count()
    {
        ProcessorTopology topology = SixCoreTopology();
        string root = CudaRuntime();

        TtsProviderDescription description = new PhononProvider(
            Options(root) with
            {
                Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root),
                LaunchPlan = ChildLaunchPlan.ForGpuRequests(topology, 3),
            },
            new ScriptedCapabilityProbe(
                new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.Reported, new Version(8, 6), "")))
            .Describe();

        Assert.Equal(3, description.UsableConcurrency);
    }

    [Fact]
    public void Describe_and_synthesize_name_a_missing_executable_as_provider_unavailable()
    {
        string runtime = Runtime();
        File.Delete(Path.Combine(runtime, "ptts.exe"));
        var provider = new PhononProvider(Options(runtime));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("ptts.exe", description.AvailabilityReason, StringComparison.Ordinal);

        string destination = Destination();
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(UsVoice, "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains("ptts.exe", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Describe_and_synthesize_name_missing_weights_as_provider_unavailable()
    {
        string runtime = Runtime();
        File.Delete(Path.Combine(runtime, "model", "model.q8.gguf"));
        var provider = new PhononProvider(Options(runtime));

        TtsProviderDescription description = provider.Describe();

        Assert.False(description.Available);
        Assert.Contains("model.q8.gguf", description.AvailabilityReason, StringComparison.Ordinal);

        string destination = Destination();
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(UsVoice, "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains("model.q8.gguf", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void A_cuda_runtime_missing_a_runtime_library_is_provider_unavailable()
    {
        // ptts loads these libraries before it can load any weights, so the absent one is named
        // ahead of the checkpoint check.
        string root = CudaRuntime();
        PhononRuntimeVariant cuda = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root);
        string library = Path.Combine(cuda.RuntimeDirectory, "cudart64_12.dll");
        File.Delete(library);

        TtsProviderDescription description = CudaProvider(root).Describe();

        Assert.False(description.Available);
        Assert.Contains("cudart64_12.dll", description.AvailabilityReason, StringComparison.Ordinal);
        Assert.Contains(library, description.AvailabilityReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_complete_cuda_runtime_is_available()
    {
        string root = CudaRuntime();

        TtsProviderDescription description = CudaProvider(root).Describe();

        Assert.True(description.Available);
        Assert.Null(description.AvailabilityReason);
        Assert.Equal("cuda", description.Device);
    }

    [Fact]
    public void Two_device_modes_over_one_phonon_root_report_different_runtime_revisions()
    {
        // Both executables exist, so the difference can only come from the device and weight facts
        // the variant hashes, which is what keeps a CUDA install from being accepted as a CPU one.
        string runtime = Runtime();
        string cudaRoot = Path.Combine(Path.GetDirectoryName(runtime)!, "phonon-cuda");
        Directory.CreateDirectory(cudaRoot);
        File.WriteAllBytes(Path.Combine(cudaRoot, "ptts.exe"), [0x4D, 0x5A]);

        TtsProviderDescription cpu = new PhononProvider(Options(runtime)).Describe();
        TtsProviderDescription cuda = new PhononProvider(Options(runtime) with
        {
            Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, runtime),
        }).Describe();

        Assert.Equal("cpu", cpu.Device);
        Assert.Equal("cuda", cuda.Device);
        Assert.StartsWith("sha256:", cpu.RuntimeRevision, StringComparison.Ordinal);
        Assert.StartsWith("sha256:", cuda.RuntimeRevision, StringComparison.Ordinal);
        Assert.NotEqual(cpu.RuntimeRevision, cuda.RuntimeRevision);
    }

    [Fact]
    public void Catalog_of_an_absent_file_is_provider_unavailable()
    {
        string runtime = Runtime();
        File.Delete(Path.Combine(runtime, "voices.jsonl"));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(
            () => new PhononProvider(Options(runtime)).Catalog(CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
    }

    [Fact]
    public void Catalog_reads_the_pinned_file_again_on_every_call()
    {
        string runtime = Runtime();
        var provider = new PhononProvider(Options(runtime));

        TtsCatalogResult first = provider.Catalog(CancellationToken.None);
        TtsCatalogResult second = provider.Catalog(CancellationToken.None);

        Assert.NotEmpty(first.Records);
        Assert.Equal(first.Records, second.Records);
        Assert.Equal(first.SourceRevision, second.SourceRevision);
        Assert.All(first.Records, record => Assert.Equal(PhononProvider.ProviderId, record.Reference.Provider));
    }

    [Fact]
    public void A_foreign_voice_reference_is_an_invalid_request_before_any_child()
    {
        PhononProvider provider = ProviderWithNoExecutable();

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("edge", "en-US-AriaNeural"), "Hello.", Destination()),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void Blank_text_is_an_invalid_request()
    {
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => ProviderWithNoExecutable().Synthesize(
            new TtsSynthesisRequest(UsVoice, "   ", Destination()),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void Text_over_the_chunk_limit_is_an_invalid_request()
    {
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => ProviderWithNoExecutable().Synthesize(
            new TtsSynthesisRequest(UsVoice, new string('a', 2001), Destination()),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void Text_at_the_chunk_limit_is_not_rejected_for_its_length()
    {
        // The limit is 2,000 scalars, so exactly 2,000 must reach the runtime check instead of the
        // request check; a runtime without an executable reports that check, which proves the
        // length passed.
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => ProviderWithNoExecutable().Synthesize(
            new TtsSynthesisRequest(UsVoice, new string('a', 2000), Destination()),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
    }

    [Fact]
    public void A_non_default_setting_is_an_invalid_request()
    {
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => ProviderWithNoExecutable().Synthesize(
            new TtsSynthesisRequest(UsVoice, "Hello.", Destination()),
            TtsSynthesisSettings.Default with { Rate = "+10%" },
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.InvalidRequest, failure.Category);
    }

    [Fact]
    public void A_voice_asset_the_catalogue_names_but_the_runtime_lacks_is_provider_unavailable()
    {
        // The executable and the weights are real files here, so only the absent voice asset can
        // explain the rejection.
        string runtime = Runtime();
        string destination = Destination();

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => new PhononProvider(Options(runtime))
            .Synthesize(
                new TtsSynthesisRequest(new VoiceReference("phonon", "ghost"), "Hello.", destination),
                TtsSynthesisSettings.Default,
                CancellationToken.None));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains("ghost", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void A_cancelled_call_throws_before_any_child()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // A cancelled run is not a TTS failure: it is the caller's own outcome, and it reaches the
        // caller as the cancellation it is. The runtime here has no real executable, so a child
        // that started would surface as a provider failure instead.
        Assert.ThrowsAny<OperationCanceledException>(() => Provider().Synthesize(
            new TtsSynthesisRequest(UsVoice, "Hello.", Destination()),
            TtsSynthesisSettings.Default,
            cancellation.Token));
    }

    [Fact]
    public void A_file_the_declared_format_does_not_describe_is_a_local_output_failure()
    {
        // A child can exit cleanly and still leave something that is not the WAV the provider
        // declares. ptts made no claim about that file, so the chunk is a local output failure:
        // there is nothing about the text or the voice left to retry.
        string destination = Path.Combine(WorkPaths.NewCaseDirectory("phonon-garbage"), "chunk.wav");
        File.WriteAllText(destination, "this is not a RIFF file", new UTF8Encoding(false));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => PhononProvider.Complete(
            new TtsSynthesisRequest(UsVoice, "Hello.", destination), destination));

        Assert.Equal(TtsFailureCategory.LocalOutput, failure.Category);
    }

    [Fact]
    public void A_wav_outside_the_declared_profile_is_a_local_output_failure()
    {
        // A well-formed WAV at the wrong sample rate is still not the file this provider promises,
        // so the same category applies rather than a synthesis failure.
        string destination = Path.Combine(WorkPaths.NewCaseDirectory("phonon-wrong-rate"), "chunk.wav");
        File.WriteAllBytes(destination, ConversionTestSupport.WavFrames(2400, sampleRateHz: 16000));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => PhononProvider.Complete(
            new TtsSynthesisRequest(UsVoice, "Hello.", destination), destination));

        Assert.Equal(TtsFailureCategory.LocalOutput, failure.Category);
    }

    [Fact]
    public void Catalog_merges_custom_voices_as_non_builtin_rows_with_their_raw_accent()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-custom-catalog");
        PhononCustomVoiceCatalogTests.WriteVoice(
            area, "Cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors",
            provider: "phonon", name: "Cherie (French seductress)", accent: "FR",
            note: "The full description.");
        PhononProvider provider = new(Options(Runtime()) with
        {
            CustomVoiceAreaRoot = area,
            CustomCatalogRoot = Path.Combine(area, "..", "catalog-phonon"),
        });

        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);

        VoiceCatalogRecord custom = Assert.Single(
            catalog.Records, record => record.Reference.VoiceId == "ZjWxok9oqU7f1lio.ba7a5a45");
        Assert.False(custom.BuiltIn);
        Assert.True(custom.Available);
        Assert.Equal("Cherie (French seductress)", custom.DisplayName);
        Assert.Equal("The full description.", custom.Description);
        Assert.Equal(VoiceAccent.Unknown, custom.Accent);
        Assert.Equal("FR", custom.AccentCode);
        Assert.Equal(catalog.SourceRevision, custom.SourceRevision);
        Assert.Contains(catalog.Records, record => record.Reference.VoiceId == "us-female" && record.BuiltIn);
    }

    [Fact]
    public void Catalog_keeps_the_pinned_revision_when_a_custom_tensor_is_replaced()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-custom-replace");
        PhononCustomVoiceCatalogTests.WriteVoice(area, "Kept", "kept-id@1.safetensors", provider: "phonon");
        string source = Path.Combine(area, "Kept", "kept-id@1.safetensors");
        PhononProviderOptions options = Options(Runtime()) with
        {
            CustomVoiceAreaRoot = area,
            CustomCatalogRoot = Path.Combine(area, "..", "catalog-phonon"),
        };
        PhononProvider provider = new(options);

        TtsCatalogResult first = provider.Catalog(CancellationToken.None);
        File.WriteAllBytes(source, [0xDE, 0xAD, 0xBE, 0xEF]);
        TtsCatalogResult second = provider.Catalog(CancellationToken.None);

        Assert.Equal(first.SourceRevision, second.SourceRevision);
        VoiceCatalogRecord custom = Assert.Single(
            second.Records, record => record.Reference.VoiceId == "kept-id");
        Assert.Equal(first.Records.Single(record => record.Reference.VoiceId == "kept-id"), custom);
    }

    [Fact]
    public void Catalog_lists_a_damaged_custom_voice_as_visible_but_unavailable()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-custom-damaged");
        PhononCustomVoiceCatalogTests.WriteVoice(area, "Torn", "torn-id@2.safetensors", provider: "phonon");
        File.WriteAllText(
            Path.Combine(area, "Torn", "voice.json"), "{ broken", new UTF8Encoding(false));
        PhononProvider provider = new(Options(Runtime()) with
        {
            CustomVoiceAreaRoot = area,
            CustomCatalogRoot = Path.Combine(area, "..", "catalog-phonon"),
        });

        TtsCatalogResult catalog = provider.Catalog(CancellationToken.None);

        VoiceCatalogRecord torn = Assert.Single(
            catalog.Records, record => record.Reference.VoiceId == "torn-id");
        Assert.False(torn.Available);
        Assert.False(torn.BuiltIn);
        Assert.False(string.IsNullOrWhiteSpace(torn.ProblemReason));
    }

    [Fact]
    public void Synthesize_stages_a_custom_voice_and_runs_its_child_against_the_staged_catalog()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-custom-route");
        PhononCustomVoiceCatalogTests.WriteVoice(
            area, "Cherie", "ZjWxok9oqU7f1lio.ba7a5a45@300.safetensors",
            provider: "phonon", name: "Cherie", accent: "FR");
        string runtime = Runtime();
        PhononProvider provider = new(Options(runtime) with
        {
            CustomVoiceAreaRoot = area,
            CustomCatalogRoot = Path.Combine(area, "..", "catalog-phonon"),
        });
        string destination = Destination();

        // The stand-in executable is not a Windows program, so reaching a spawn failure proves
        // every provider check passed, including custom resolution.
        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(
                new VoiceReference("phonon", "ZjWxok9oqU7f1lio.ba7a5a45"), "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureKind.SpawnFailed, failure.Kind);
        Assert.False(File.Exists(destination));
        string stage = Path.Combine(area, "..", "catalog-phonon");
        Assert.True(File.Exists(Path.Combine(stage, "voices.jsonl")));
        Assert.True(File.Exists(Path.Combine(stage, "voices", "ZjWxok9oqU7f1lio.ba7a5a45.safetensors")));
        Assert.False(File.Exists(Path.Combine(runtime, "voices", "ZjWxok9oqU7f1lio.ba7a5a45.safetensors")));

        // A configured custom area leaves the built-in route alone.
        TtsFailedException builtin = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(UsVoice, "Hello.", Destination()),
            TtsSynthesisSettings.Default,
            CancellationToken.None));
        Assert.Equal(TtsFailureKind.SpawnFailed, builtin.Kind);
    }

    [Fact]
    public void Synthesize_names_a_damaged_custom_voice_instead_of_running_ptts()
    {
        string area = WorkPaths.NewCaseDirectory("phonon-custom-damaged-route");
        PhononCustomVoiceCatalogTests.WriteVoice(area, "Torn", "torn-id@2.safetensors", provider: "phonon");
        File.WriteAllText(
            Path.Combine(area, "Torn", "voice.json"), "{ broken", new UTF8Encoding(false));
        PhononProvider provider = new(Options(Runtime()) with
        {
            CustomVoiceAreaRoot = area,
            CustomCatalogRoot = Path.Combine(area, "..", "catalog-phonon"),
        });
        string destination = Destination();

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => provider.Synthesize(
            new TtsSynthesisRequest(new VoiceReference("phonon", "torn-id"), "Hello.", destination),
            TtsSynthesisSettings.Default,
            CancellationToken.None));

        Assert.Equal(TtsFailureCategory.VoiceUnusable, failure.Category);
        Assert.False(File.Exists(destination));
    }

    private static readonly VoiceReference UsVoice = new("phonon", "us-female");

    private static PhononProvider Provider() => new(Options(Runtime()));

    /// <summary>
    /// A provider over a complete scratch runtime whose executable has been removed. Every request
    /// rejection must be provable here: a run that reached the child would report
    /// <see cref="TtsFailureCategory.ProviderUnavailable"/> instead, so a category of
    /// <see cref="TtsFailureCategory.InvalidRequest"/> proves no child was started.
    /// </summary>
    private static PhononProvider ProviderWithNoExecutable()
    {
        string runtime = Runtime();
        File.Delete(Path.Combine(runtime, "ptts.exe"));
        return new PhononProvider(Options(runtime));
    }

    /// <summary>
    /// A scratch runtime with the two assets the provider can check without running ptts: a
    /// stand-in executable and an empty weights file. The executable is never started by these
    /// tests, so a copy of a real one is not needed and none is made from the cache.
    /// </summary>
    internal static string Runtime()
    {
        // The CUDA runtime is a sibling of this folder, so the case directory stays unique per
        // test and the sibling does too.
        string runtime = Path.Combine(WorkPaths.NewCaseDirectory("phonon-runtime"), "phonon");
        Directory.CreateDirectory(runtime);
        File.WriteAllBytes(Path.Combine(runtime, "ptts.exe"), [0x4D, 0x5A]);
        string model = Path.Combine(runtime, "model");
        Directory.CreateDirectory(model);
        File.WriteAllBytes(Path.Combine(model, "model.q8.gguf"), []);
        string voices = Path.Combine(runtime, "voices");
        Directory.CreateDirectory(voices);
        File.WriteAllBytes(Path.Combine(voices, "us-female.safetensors"), [0x01]);
        // "ghost" is catalogued but has no asset, which is the disagreement the provider reports;
        // "us-female" is the complete voice.
        File.WriteAllText(
            Path.Combine(runtime, "voices.jsonl"),
            PhononCatalogTests.Row("us-female", "en", "en-us", "female") + "\n"
            + PhononCatalogTests.Row("ghost", "en", "en-gb", "male") + "\n",
            new UTF8Encoding(false));
        return runtime;
    }

    /// <summary>
    /// A scratch CUDA runtime: the <c>phonon-cuda</c> sibling of a CPU scratch root, staged with
    /// the executable, the float weights, the catalogue, and every runtime library the variant
    /// needs. The CPU root is returned so <see cref="Options"/> can build the same case's paths.
    /// </summary>
    internal static string CudaRuntime()
    {
        string root = Runtime();
        PhononRuntimeVariant cuda = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root);
        Directory.CreateDirectory(cuda.RuntimeDirectory);
        File.WriteAllBytes(cuda.ExecutablePath, [0x4D, 0x5A]);
        Directory.CreateDirectory(cuda.ModelPath);
        File.WriteAllBytes(cuda.WeightsPath, []);
        foreach (string library in cuda.RequiredLibraries)
            File.WriteAllBytes(Path.Combine(cuda.RuntimeDirectory, library), [0x4D, 0x5A]);
        File.WriteAllText(
            Path.Combine(cuda.RuntimeDirectory, "voices.jsonl"),
            PhononCatalogTests.Row("us-female", "en", "en-us", "female") + "\n",
            new UTF8Encoding(false));
        return root;
    }

    private static PhononProvider CudaProvider(string root) => new(
        Options(root) with { Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cuda, root) },
        new ScriptedCapabilityProbe(
            new ComputeCapabilityProbeResult(ComputeCapabilityProbeStatus.Reported, new Version(8, 6), "")));

    private static string Destination() =>
        Path.Combine(WorkPaths.NewCaseDirectory("phonon-destination"), "chunk.wav");

    /// <summary>Six physical cores of two SMT siblings each, as the launcher reads them.</summary>
    private static ProcessorTopology SixCoreTopology() => new(
        0,
        [
            new ProcessorCore(0, 0b11L),
            new ProcessorCore(1, 0b1100L),
            new ProcessorCore(2, 0b110000L),
            new ProcessorCore(3, 0b11000000L),
            new ProcessorCore(4, 0b1100000000L),
            new ProcessorCore(5, 0b110000000000L),
        ]);

    internal static PhononProviderOptions Options(string runtime) => new()
    {
        Variant = PhononRuntimeVariant.ForDevice(PhononDevice.Cpu, runtime),
        LaunchPlan = ChildLaunchPlan.ForSynthesis(ProcessorTopology.Read(), 2),
        Deadline = TimeSpan.FromMinutes(1),
    };
}
