using System.Text.Json;

namespace StoneText.App.WorkerClient;

/// <summary>One parsed protocol line: the common event shape every worker client shares.</summary>
internal sealed record WorkerLine(
    int Protocol,
    string? Id,
    string? Event,
    string? Message,
    string? Result,
    JsonElement? Measurements,
    int? Percent,
    string? Stage);

internal static class WorkerLines
{
    private static readonly JsonSerializerOptions ParseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public static WorkerLine? Parse(string line) =>
        JsonSerializer.Deserialize<WorkerLine>(line, ParseOptions);
}
