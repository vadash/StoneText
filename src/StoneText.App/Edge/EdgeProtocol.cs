using System.Text.Json;
using System.Text.Json.Serialization;
using StoneText.App.Speech;

namespace StoneText.App.Edge;

/// <summary>Versioned JSON-lines protocol events and requests for the Edge worker.</summary>
public static class EdgeProtocol
{
    public const int Version = 1;

    /// <summary>Worker error-event categories, mapped one-to-one onto <see cref="TtsFailureCategory"/>.</summary>
    public const string CategoryProviderUnavailable = "provider_unavailable";
    public const string CategoryVoiceUnusable = "voice_unusable";
    public const string CategoryInvalidRequest = "invalid_request";
    public const string CategorySynthesis = "synthesis";
    public const string CategoryLocalOutput = "local_output";

    private static readonly JsonSerializerOptions EventOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    public sealed record EdgeWorkerEvent(
        int Protocol,
        string? Id,
        string? Event,
        string? Message,
        string? Result,
        string? Category,
        JsonElement? Voices,
        string? SourceRevision,
        double? DurationSeconds,
        long? AudioBytes)
    {
        public bool IsProtocolMismatch => Protocol != Version;
    }

    public static EdgeWorkerEvent? Parse(string line) =>
        JsonSerializer.Deserialize<EdgeWorkerEvent>(line, EventOptions);

    public static string CatalogRequest(string correlationId) =>
        JsonSerializer.Serialize(new { protocol = Version, id = correlationId, op = "catalog" });

    private static readonly JsonSerializerOptions SynthesizeOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string SynthesizeRequest(
        string correlationId, string voice, string text, string destinationPath, string? rate = null) =>
        JsonSerializer.Serialize(new
        {
            protocol = Version,
            id = correlationId,
            op = "synthesize",
            voice,
            text,
            dest = destinationPath,
            rate,
        }, SynthesizeOptions);

    public static string CancelRequest(string correlationId) =>
        JsonSerializer.Serialize(new { protocol = Version, id = correlationId, op = "cancel" });
}
