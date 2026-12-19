using System.Text.Json;
using System.Text.Json.Serialization;
using StoneText.App.Speech;

namespace StoneText.App.OmniVoice;

/// <summary>
/// Versioned JSON-lines protocol events and requests for the resident OmniVoice worker. The
/// worker serves many synthesize requests over one session, so this type carries the request
/// shape and the done event the provider verifies itself; the session already verifies the
/// correlation id and the protocol version before a done line reaches here.
/// </summary>
internal static class OmniVoiceProtocol
{
    public const int Version = 1;

    public const string EventDone = "done";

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

    private static readonly JsonSerializerOptions RequestOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal sealed record OmniVoiceEvent(
        string? Id,
        string? Event,
        string? Category,
        long? AudioBytes,
        double? DurationSeconds,
        double? PeakVramGib);

    /// <summary>
    /// One synthesize request line. The design instruction is the provider's own instruct string
    /// for the chosen voice, which the catalog supplies; the provider never derives it from text
    /// or from a generated name. The optional anchor path pins the voice identity, the seed makes
    /// a normal attempt reproducible while a retry explores a new sample, and the language names
    /// the spoken language. A null optional field is omitted from the line.
    /// </summary>
    public static string SynthesizeRequest(
        string correlationId,
        string voice,
        string text,
        string instruct,
        string destinationPath,
        string? anchorPath = null,
        int? seed = null,
        string? language = null,
        double? speed = null) =>
        JsonSerializer.Serialize(new
        {
            protocol = Version,
            id = correlationId,
            op = "synthesize",
            voice,
            text,
            instruct,
            anchor_path = anchorPath,
            seed,
            language,
            speed,
            dest = destinationPath,
        }, RequestOptions);

    /// <summary>
    /// One custom-voice synthesize request line. The reference clip is selected from the voice's
    /// own pool at synthesis time, so the request carries the absolute clip path and its exact
    /// transcript, plus the optional deterministic seed and language. A null optional field is
    /// omitted from the line.
    /// </summary>
    public static string CustomSynthesizeRequest(
        string correlationId,
        string voice,
        string text,
        string refAudio,
        string refText,
        string destinationPath,
        int? seed = null,
        string? language = null,
        double? speed = null) =>
        JsonSerializer.Serialize(new
        {
            protocol = Version,
            id = correlationId,
            op = "synthesize",
            voice,
            text,
            ref_audio = refAudio,
            ref_text = refText,
            seed,
            language,
            speed,
            dest = destinationPath,
        }, RequestOptions);

    /// <summary>The cancel control line naming the one request to cancel.</summary>
    public static string CancelRequest(string correlationId) =>
        JsonSerializer.Serialize(new { protocol = Version, id = correlationId, op = "cancel" });

    /// <summary>The parsed line, or null when the line is not a JSON object the worker protocol describes.</summary>
    public static OmniVoiceEvent? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<OmniVoiceEvent>(line, EventOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The done event, or a malformed-response failure when the line is not one. A session that
    /// completed a round can still hand back an event the provider must not read as completion.
    /// </summary>
    public static OmniVoiceEvent ParseDone(string line)
    {
        OmniVoiceEvent? parsed = Parse(line);
        if (parsed is null || !string.Equals(parsed.Event, EventDone, StringComparison.Ordinal))
        {
            throw new TtsFailedException(
                $"OmniVoice worker reported a completion that is not a done event: '{Truncate(line)}'.",
                TtsFailureKind.MalformedResponse);
        }
        return parsed;
    }

    private static string Truncate(string text) => text.Length <= 2000 ? text : text[..2000] + "…";
}
