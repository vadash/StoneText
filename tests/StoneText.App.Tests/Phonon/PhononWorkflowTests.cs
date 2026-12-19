using System.Text.Json;
using StoneText.App.Conversion;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The workflow-level Phonon proofs: an all-local book commits WAV chunks, exports its parts, and
/// accepts or rejects a declared duration at the boundary of the commit tolerance. These run a
/// scripted <c>phonon</c> provider and need no binary; the proofs that a real ptts child writes a
/// measurable WAV live in <see cref="PhononProductionWorkerTests"/>.
/// </summary>
public sealed class PhononWorkflowTests
{
    /// <summary>
    /// The commit tolerance: a declared duration this far from the measured one still commits,
    /// which is the widest gap any scripted report below is allowed to leave.
    /// </summary>
    private const double Tolerance = 0.05;

    [Fact]
    public async Task An_all_phonon_book_converts_and_exports_opus_parts()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("phonon-workflow-all");
        ReadyWorkflow ready = Create(caseDirectory, declaredSamples: 2400);
        using var capture = new WorkTreeCapture(ready.Tree.Root, Path.Combine(caseDirectory, "completed-work"));

        await ready.Workflow.StartConversionAsync(CancellationToken.None, capture.AtFinalized);

        Assert.Equal(ConversionPhase.Completed, ready.Workflow.ReadSnapshot().Conversion.Phase);
        Assert.True(capture.Captured, "The run never reported finalized, so its work tree was not captured.");
        string native = ConversionWorkTree.Open(capture.CopyRoot).Native;
        string[] audio = Directory.GetFiles(native).Where(path => Path.GetExtension(path) != ".json").ToArray();
        Assert.Equal(10, audio.Length);
        Assert.DoesNotContain(audio, path => Path.GetExtension(path) == ".mp3");
        Assert.All(audio, path => Assert.Equal(".wav", Path.GetExtension(path)));

        string[] records = Directory.GetFiles(native, "*.json");
        Assert.Equal(10, records.Length);
        foreach (string record in records)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(record));
            JsonElement format = document.RootElement.GetProperty("chunk").GetProperty("format");
            Assert.Equal("wav", format.GetProperty("container").GetString());
            Assert.Equal(24000, format.GetProperty("sample_rate_hz").GetInt32());
            Assert.Equal(JsonValueKind.Null, format.GetProperty("target_bitrate_bps").ValueKind);
        }

        Assert.Equal(["000100.opus", "000200.opus"], ConversionTestSupport.PartFiles(ready));
    }

    [Fact]
    public async Task A_declared_duration_at_the_tolerance_boundary_still_commits()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("phonon-workflow-boundary");
        // The written file measures 0.1 s; the report claims 0.15 s, exactly the tolerance apart.
        double measured = 2400 / (double)ConversionTestSupport.WavSampleRateHz;
        double declared = 3600 / (double)ConversionTestSupport.WavSampleRateHz;
        Assert.Equal(Tolerance, Math.Abs(measured - declared), 12);
        ReadyWorkflow ready = Create(caseDirectory, declaredSamples: 3600);

        await ready.Workflow.StartConversionAsync(CancellationToken.None);

        ConversionStatus status = ready.Workflow.ReadSnapshot().Conversion;
        Assert.Equal(ConversionPhase.Completed, status.Phase);
        Assert.Equal(10, status.CompletedChunks);
        Assert.Equal(2, ConversionTestSupport.PartFiles(ready).Length);
    }

    [Fact]
    public async Task A_declared_duration_past_the_tolerance_commits_nothing()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("phonon-workflow-past-tolerance");
        // 3840 samples are 0.16 s, which is 0.06 s away from the measured 0.1 s: one step past
        // the tolerance, so the first chunk is rejected and nothing is committed.
        double measured = 2400 / (double)ConversionTestSupport.WavSampleRateHz;
        double declared = 3840 / (double)ConversionTestSupport.WavSampleRateHz;
        Assert.True(Math.Abs(measured - declared) > Tolerance);
        ReadyWorkflow ready = Create(caseDirectory, declaredSamples: 3840);

        ConversionFailedException failure = await Assert.ThrowsAsync<ConversionFailedException>(
            () => ready.Workflow.StartConversionAsync(CancellationToken.None));

        Assert.Equal(ConversionStage.Synthesis, failure.Stage);
        Assert.Empty(Directory.GetFiles(ready.Tree.Native));
    }

    /// <summary>
    /// A ready book whose every role speaks through the scripted Phonon provider, which writes a
    /// 0.1 s WAV and reports the sample count the test names.
    /// </summary>
    private static ReadyWorkflow Create(string caseDirectory, int declaredSamples)
    {
        // The two fallback rows only accept a gendered offline voice, so the fixture catalog
        // carries real genders instead of the generic unknown ones.
        var provider = new ScriptedProvider(
            ScriptedProviderDescriptions.OfflineVoices(
                (ReadyBook.NarratorVoice, VoiceGender.Female),
                (ReadyBook.UnknownVoice, VoiceGender.Male),
                (ReadyBook.TomVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.FemaleFallbackVoice, VoiceGender.Female),
                (ScriptedProviderDescriptions.MaleFallbackVoice, VoiceGender.Male)),
            ScriptedProvider.WavWriting(ConversionTestSupport.WavFrames(2400), declaredSamples),
            ScriptedProviderDescriptions.Wav);
        return ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 1,
            voiceProvider: ScriptedProviderDescriptions.WavProviderId);
    }
}
