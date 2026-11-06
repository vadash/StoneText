using System.Text.Json;
using StoneText.App.Stt;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Stt;

/// <summary>
/// The STT adapter's translation of the shared protocol machine's neutral stops, proven
/// in-process against the scripted transport: every worker error category maps one-to-one onto
/// an STT failure, malformed audio is a named category, and the transport stops stay
/// transport-side with no STT category. No test here spawns a process.
/// </summary>
public sealed class SttFailureMappingTests
{
    public static TheoryData<string, SttFailureCategory> FailureModes => new()
    {
        { "audio_unreadable", SttFailureCategory.AudioUnreadable },
        { "invalid_request", SttFailureCategory.InvalidRequest },
        { "engine_unavailable", SttFailureCategory.EngineUnavailable },
        { "transcription_failed", SttFailureCategory.TranscriptionFailed },
        { "local_output", SttFailureCategory.LocalOutput },
    };

    [Theory]
    [MemberData(nameof(FailureModes))]
    public void Transcribe_failures_map_onto_typed_categories(string category, SttFailureCategory expected)
    {
        var transport = new ScriptedWorkerTransport();
        ScriptError(transport, category, "canned " + category);

        SttFailedException failure = Assert.Throws<SttFailedException>(
            () => new SttWorkerClient(transport).Run(Options(), CancellationToken.None));

        Assert.Equal(SttFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(expected, failure.Category);
        Assert.DoesNotContain("Traceback", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Malformed_audio_is_a_named_category_not_a_crash()
    {
        var transport = new ScriptedWorkerTransport();
        ScriptError(transport, "audio_unreadable", "canned malformed audio");

        SttFailedException failure = Assert.Throws<SttFailedException>(
            () => new SttWorkerClient(transport).Run(Options(), CancellationToken.None));

        Assert.Equal(SttFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(SttFailureCategory.AudioUnreadable, failure.Category);
        Assert.Contains("canned malformed audio", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Malformed_response_stays_transport_side_with_no_category()
    {
        var transport = new ScriptedWorkerTransport();
        transport.OnStart = child =>
        {
            child.Stdout.Enqueue(Line(1, null, "started"));
            child.Stdout.Enqueue("not-json");
        };

        SttFailedException failure = Assert.Throws<SttFailedException>(
            () => new SttWorkerClient(transport).Run(Options(), CancellationToken.None));

        Assert.Equal(SttFailureKind.MalformedResponse, failure.Kind);
        Assert.Null(failure.Category);
    }

    private static SttWorkerRunOptions Options()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("stt-hardening");
        return new SttWorkerRunOptions
        {
            PythonExecutable = "python",
            WorkerScript = "worker.py",
            WorkingDirectory = caseDirectory,
            RequestLine = SttProtocol.TranscribeRequest("corr-stt", Path.Combine(caseDirectory, "chapter.wav")),
            CorrelationId = "corr-stt",
            HandshakeTimeout = TimeSpan.FromSeconds(5),
            TotalTimeout = TimeSpan.FromSeconds(30),
            ExitTimeout = TimeSpan.FromSeconds(5),
            CancelGracePeriod = TimeSpan.FromSeconds(5),
        };
    }

    private static void ScriptError(ScriptedWorkerTransport transport, string category, string message)
    {
        transport.OnStart = child =>
        {
            child.Stdout.Enqueue(Line(1, null, "started"));
            child.OnStdinLine = _ =>
            {
                child.Stdout.Enqueue(JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["protocol"] = 1,
                    ["id"] = "corr-stt",
                    ["event"] = "error",
                    ["category"] = category,
                    ["message"] = message,
                }));
                child.ExitAfter(50, 1);
            };
        };
    }

    private static string Line(int protocol, string? id, string @event) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["protocol"] = protocol,
            ["id"] = id,
            ["event"] = @event,
        });
}
