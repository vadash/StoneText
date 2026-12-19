using System.Text.Json;

namespace StoneText.App.Stt;

/// <summary>Versioned JSON-lines protocol events and requests for the isolated STT worker.</summary>
public static class SttProtocol
{
    public const int Version = 1;

    /// <summary>The worker's default transcription batch size and the range the setting accepts.</summary>
    public const int DefaultBatchSize = 4;
    public const int MinBatchSize = 1;
    public const int MaxBatchSize = 8;

    /// <summary>Worker error-event categories, mapped one-to-one onto <see cref="SttFailureCategory"/>.</summary>
    public const string CategoryAudioUnreadable = "audio_unreadable";
    public const string CategoryInvalidRequest = "invalid_request";
    public const string CategoryEngineUnavailable = "engine_unavailable";
    public const string CategoryTranscriptionFailed = "transcription_failed";
    public const string CategoryLocalOutput = "local_output";

    private static readonly JsonSerializerOptions EventOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// One transcribed word on the merged timeline. <paramref name="Speaker"/> is the diarization
    /// label the worker merged onto the word; a worker from before the diarized pipeline carries
    /// none, so older fixtures still decode. <paramref name="Overlap"/> marks speech two or more
    /// speakers covered at once; a worker that never sets it decodes as false.
    /// </summary>
    public sealed record SttWord(string Text, double Start, double End, string? Speaker = null, bool Overlap = false);

    public sealed record SttWorkerEvent(
        int Protocol,
        string? Id,
        string? Event,
        string? Message,
        string? Category,
        JsonElement? Words,
        string? Transcript = null,
        double? DurationSeconds = null,
        string? Device = null)
    {
        public bool IsProtocolMismatch => Protocol != Version;

        /// <summary>
        /// The done event's words in spoken order. A done event without words, or with a word
        /// whose time span runs backwards, is a malformed response, never completion.
        /// </summary>
        public IReadOnlyList<SttWord> DecodedWords()
        {
            if (!string.Equals(Event, "done", StringComparison.Ordinal))
                throw new SttFailedException(
                    $"STT worker reported a completion that is not a done event: '{Event}'.",
                    SttFailureKind.MalformedResponse);
            if (Words is not { ValueKind: JsonValueKind.Array })
                throw new SttFailedException(
                    "STT worker reported completion without a word list.",
                    SttFailureKind.MalformedResponse);
            var decoded = new List<SttWord>();
            foreach (JsonElement word in Words.Value.EnumerateArray())
            {
                string? text = OptionalString(word, "text");
                double? start = OptionalDouble(word, "start");
                double? end = OptionalDouble(word, "end");
                if (text is null || start is null || end is null)
                    throw new SttFailedException(
                        "STT worker reported a word without text, start, and end.",
                        SttFailureKind.MalformedResponse);
                if (start < 0 || end < start)
                    throw new SttFailedException(
                        $"STT worker reported a word with a backwards time span: '{text}'.",
                        SttFailureKind.MalformedResponse);
                decoded.Add(new SttWord(
                    text, start.Value, end.Value, OptionalString(word, "speaker"), OptionalBool(word, "overlap")));
            }
            return decoded;
        }

        private static bool OptionalBool(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : false;

        private static string? OptionalString(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static double? OptionalDouble(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out double number)
                ? number
                : null;
    }

    public static SttWorkerEvent? Parse(string line) =>
        JsonSerializer.Deserialize<SttWorkerEvent>(line, EventOptions);

    /// <summary>
    /// The done event, or a malformed-response failure when the line is not one. Words decode
    /// here, so a done event without a usable word list is a malformed response, never silence.
    /// </summary>
    public static SttWorkerEvent ParseDone(string line)
    {
        SttWorkerEvent? parsed = Parse(line);
        if (parsed is null || !string.Equals(parsed.Event, "done", StringComparison.Ordinal))
        {
            throw new SttFailedException(
                $"STT worker reported a completion that is not a done event: '{Truncate(line)}'.",
                SttFailureKind.MalformedResponse);
        }
        parsed.DecodedWords();
        return parsed;
    }

    /// <summary>
    /// One transcribe-only request line naming one audio file to transcribe without diarization:
    /// faster-whisper alone answers with the transcript text, the measured duration, and the
    /// device that ran it. The worker stays resident across these requests and caches its model.
    /// </summary>
    public static string TranscribeOnlyRequest(
        string correlationId, string audioPath, int batchSize = DefaultBatchSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, MinBatchSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, MaxBatchSize);
        return JsonSerializer.Serialize(new
        {
            protocol = Version,
            id = correlationId,
            op = "transcribe_only",
            audio = audioPath,
            batch_size = batchSize,
        });
    }

    /// <summary>
    /// One transcribe request line naming the one merged audio file to transcribe and the
    /// transcription batch size the worker runs with.
    /// </summary>
    public static string TranscribeRequest(
        string correlationId, string audioPath, int batchSize = DefaultBatchSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, MinBatchSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, MaxBatchSize);
        return JsonSerializer.Serialize(new
        {
            protocol = Version,
            id = correlationId,
            op = "transcribe",
            audio = audioPath,
            batch_size = batchSize,
        });
    }

    private static string Truncate(string text) => text.Length <= 2000 ? text : text[..2000] + "…";
}
