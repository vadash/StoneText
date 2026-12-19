using StoneText.App.Stt;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// One transcription through a fixture STT worker over real IPC: the canned done event's
/// ordered punctuated words reach the caller with their start and end times. The fixture stages
/// through the pinned embeddable interpreter, so this stays in the fast tier.
/// </summary>
[Collection("WorkerProcesses")]
[Trait("Tier", "Integration")]
public sealed class SttFixtureWorkerTests
{
    [Fact]
    public void Transcribe_returns_canned_words_over_real_ipc()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("stt-fixture");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        string correlationId = Guid.NewGuid().ToString("D");
        using var job = StoneText.App.ProcessControl.JobObject.CreateKillOnClose();
        var client = new SttWorkerClient(job);
        var options = new SttWorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "stt_fixture_worker.py"),
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
            RequestLine = SttProtocol.TranscribeRequest(correlationId, Path.Combine(caseDirectory, "chapter.wav")),
            CorrelationId = correlationId,
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
            ExitTimeout = TimeSpan.FromSeconds(60),
            CancelGracePeriod = TimeSpan.FromSeconds(30),
        };

        SttWorkerOutcome outcome = client.Run(options, CancellationToken.None);

        IReadOnlyList<SttProtocol.SttWord> words = outcome.Words;
        Assert.Equal(2, words.Count);
        Assert.Equal("Hello,", words[0].Text);
        Assert.Equal("world.", words[1].Text);
        Assert.True(words[0].Start < words[0].End, "each word carries a forward time span");
        Assert.True(words[0].End <= words[1].Start, "words arrive in spoken order");
        Assert.Equal("SPEAKER_00", words[0].Speaker);
        Assert.Equal("SPEAKER_00", words[1].Speaker);
    }

    [Fact]
    public async Task Transcribe_only_returns_transcript_and_duration_over_real_ipc_across_requests()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("stt-fixture-transcribe-only");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        using var job = StoneText.App.ProcessControl.JobObject.CreateKillOnClose();
        using var client = new SttWorkerClient(job);

        for (int request = 0; request < 2; request++)
        {
            string correlationId = Guid.NewGuid().ToString("D");
            var options = new SttWorkerRunOptions
            {
                PythonExecutable = python,
                WorkerScript = Path.Combine(scripts, "stt_fixture_worker.py"),
                WorkingDirectory = caseDirectory,
                ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
                RequestLine = SttProtocol.TranscribeOnlyRequest(
                    correlationId, Path.Combine(caseDirectory, "chapter.wav")),
                CorrelationId = correlationId,
                HandshakeTimeout = TimeSpan.FromSeconds(20),
                TotalTimeout = TimeSpan.FromSeconds(45),
                ExitTimeout = TimeSpan.FromSeconds(60),
                CancelGracePeriod = TimeSpan.FromSeconds(30),
            };

            SttTranscribeOnlyResult outcome = await client.TranscribeOnlyAsync(
                options, CancellationToken.None);

            Assert.Equal("Hello, world.", outcome.Transcript);
            Assert.Equal(0.9, outcome.DurationSeconds);
            Assert.Equal("fixture", outcome.Device);
            Assert.Equal(2, outcome.Words.Count);
        }
    }

    [Fact]
    public void Fixture_malformed_audio_is_a_named_category_over_real_ipc()
    {
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory("stt-fixture-malformed");
        string temp = Path.Combine(caseDirectory, "tmp");
        Directory.CreateDirectory(temp);
        string correlationId = Guid.NewGuid().ToString("D");
        using var job = StoneText.App.ProcessControl.JobObject.CreateKillOnClose();
        var client = new SttWorkerClient(job);
        var options = new SttWorkerRunOptions
        {
            PythonExecutable = python,
            WorkerScript = Path.Combine(scripts, "stt_fixture_worker.py"),
            WorkerArguments = "--mode malformed-audio",
            WorkingDirectory = caseDirectory,
            ChildEnvironment = new Dictionary<string, string> { ["TEMP"] = temp, ["TMP"] = temp },
            RequestLine = SttProtocol.TranscribeRequest(correlationId, Path.Combine(caseDirectory, "chapter.wav")),
            CorrelationId = correlationId,
            HandshakeTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(45),
            ExitTimeout = TimeSpan.FromSeconds(60),
            CancelGracePeriod = TimeSpan.FromSeconds(30),
        };

        SttFailedException failure = Assert.Throws<SttFailedException>(
            () => client.Run(options, CancellationToken.None));

        Assert.Equal(SttFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(SttFailureCategory.AudioUnreadable, failure.Category);
    }
}
