using System.Text.Json;

namespace StoneText.App.Analysis;

/// <summary>Versioned JSON-lines protocol events and requests shared with the Python worker.</summary>
public static class WorkerProtocol
{
    public const int Version = 1;

    public sealed record WorkerEvent(
        int Protocol,
        string? Id,
        string? Event,
        string? Message,
        string? Result,
        JsonElement? Measurements,
        int? Percent,
        string? Stage)
    {
        public bool IsProtocolMismatch => Protocol != Version;
    }

    /// <summary>One coarse worker phase update surfaced to the review UI.</summary>
    public sealed record AnalysisProgress(int Percent, string Stage);

    /// <summary>One read-only options instance: the worker emits snake_case and the client is case-insensitive.</summary>
    private static readonly JsonSerializerOptions ParseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static WorkerEvent? Parse(string line) =>
        JsonSerializer.Deserialize<WorkerEvent>(line, ParseOptions);

    public static string AnalyzeRequest(string correlationId, string input, string outputDirectory, string resultFile, string modelsRoot) =>
        JsonSerializer.Serialize(new
        {
            protocol = Version,
            id = correlationId,
            op = "analyze",
            input,
            output_dir = outputDirectory,
            result = resultFile,
            models = modelsRoot,
        });

    public static string CancelRequest(string correlationId) =>
        JsonSerializer.Serialize(new { protocol = Version, id = correlationId, op = "cancel" });

    public static string ShutdownRequest(string correlationId) =>
        JsonSerializer.Serialize(new { protocol = Version, id = correlationId, op = "shutdown" });
}
