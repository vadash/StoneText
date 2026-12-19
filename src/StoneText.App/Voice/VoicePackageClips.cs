using System.Text.Json;
using StoneText.App.Speech;

namespace StoneText.App.Voice;

/// <summary>Reads metadata and immediate WAV/transcript pairs from one custom voice folder.</summary>
internal static class VoicePackageClips
{

    public static VoicePackageReadResult Read(string packageDirectory)
    {
        string folder = Path.GetFullPath(packageDirectory);
        var clips = new List<VoicePackageFolderClip>();
        string? metadataProblem = null;
        VoicePackageMetadata? metadata = null;
        byte[]? metadataBytes = null;
        try
        {
            metadataBytes = File.ReadAllBytes(Path.Combine(folder, "voice.json"));
            metadata = ParseMetadata(metadataBytes);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            metadataProblem = $"The voice folder has no readable voice.json: {failure.Message}";
        }
        catch (JsonException failure)
        {
            metadataProblem = $"The voice folder has malformed voice.json: {failure.Message}";
        }

        try
        {
            var audioPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var transcriptPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.EnumerateFiles(folder))
            {
                string extension = Path.GetExtension(path);
                string stem = Path.GetFileNameWithoutExtension(path);
                if (extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
                    audioPaths[stem] = path;
                else if (extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    transcriptPaths[stem] = path;
            }
            foreach (string stem in audioPaths.Keys.Concat(transcriptPaths.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, NaturalFileNameComparer.Instance))
                clips.Add(ReadClip(folder, stem, audioPaths.GetValueOrDefault(stem), transcriptPaths.GetValueOrDefault(stem)));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            metadataProblem = string.Join(" ", new[] { metadataProblem, $"The voice folder could not be read: {failure.Message}" }
                .Where(reason => !string.IsNullOrWhiteSpace(reason)));
        }
        return new VoicePackageReadResult(metadata, metadataBytes, clips, metadataProblem);
    }

    private static VoicePackageFolderClip ReadClip(string folder, string stem, string? audioCandidate, string? transcriptCandidate)
    {
        string wavPath = audioCandidate ?? Path.Combine(folder, stem + ".wav");
        string transcriptPath = transcriptCandidate ?? Path.Combine(folder, stem + ".txt");
        bool hasWav = File.Exists(wavPath);
        bool hasTranscript = File.Exists(transcriptPath);
        string? transcript = null;
        string? wavProblem = null;
        double? duration = null;
        var problems = new List<string>();
        if (!hasWav)
            problems.Add($"{Path.GetFileName(transcriptPath)} is an orphaned transcript: {Path.GetFileName(wavPath)} is missing.");
        else
        {
            duration = TryReadDuration(wavPath, out wavProblem);
            if (duration is null)
                problems.Add($"{Path.GetFileName(wavPath)} is unreadable: {wavProblem}");
        }
        if (!hasTranscript)
            problems.Add($"{Path.GetFileName(transcriptPath)} is missing: {Path.GetFileName(wavPath)} cannot be used until it is repaired.");
        else
        {
            try
            {
                transcript = File.ReadAllText(transcriptPath);
                if (string.IsNullOrWhiteSpace(transcript))
                    problems.Add($"{Path.GetFileName(transcriptPath)} has no transcript text.");
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{Path.GetFileName(transcriptPath)} is unreadable: {failure.Message}");
            }
        }
        return new VoicePackageFolderClip(
            hasWav ? wavPath : null,
            transcriptPath,
            transcript,
            duration,
            problems.Count == 0 ? null : string.Join(" ", problems));
    }

    private static VoicePackageMetadata ParseMetadata(byte[] bytes) => VoicePackageMetadataJson.Parse(bytes);

    private static double? TryReadDuration(string path, out string? reason)
    {
        reason = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 12 || !ReadChunkId(reader).Equals("RIFF", StringComparison.Ordinal))
            {
                reason = "it is not a RIFF/WAVE file";
                return null;
            }
            long riffEnd = reader.ReadUInt32() + 8L;
            if (!ReadChunkId(reader).Equals("WAVE", StringComparison.Ordinal) || riffEnd > stream.Length || riffEnd < 12)
            {
                reason = "its RIFF/WAVE header is invalid";
                return null;
            }
            int channels = 0;
            int sampleRate = 0;
            int bits = 0;
            int blockAlign = 0;
            long byteRate = 0;
            bool hasFormat = false;
            while (stream.Position + 8 <= riffEnd)
            {
                string chunk = ReadChunkId(reader);
                uint size = reader.ReadUInt32();
                long payload = stream.Position;
                if (payload + size > riffEnd)
                {
                    reason = $"its {chunk} chunk runs past the RIFF end";
                    return null;
                }
                if (chunk == "fmt ")
                {
                    if (size < 16)
                    {
                        reason = "its format chunk is too short";
                        return null;
                    }
                    if (reader.ReadUInt16() != 1)
                    {
                        reason = "it is not PCM WAV audio";
                        return null;
                    }
                    channels = reader.ReadUInt16();
                    sampleRate = (int)reader.ReadUInt32();
                    byteRate = reader.ReadUInt32();
                    blockAlign = reader.ReadUInt16();
                    bits = reader.ReadUInt16();
                    hasFormat = true;
                }
                else if (chunk == "data" && hasFormat)
                {
                    int bytesPerSample = bits / 8;
                    if (channels <= 0 || sampleRate <= 0 || bits <= 0 || bits % 8 != 0 || blockAlign <= 0
                        || blockAlign != channels * bytesPerSample || byteRate != (long)sampleRate * blockAlign
                        || size == 0 || size % (uint)blockAlign != 0)
                    {
                        reason = "its PCM fields disagree";
                        return null;
                    }
                    return size / (double)byteRate;
                }
                stream.Position = payload + size + (size & 1);
            }
            reason = "it holds no usable format and data pair";
            return null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            reason = failure.Message;
            return null;
        }
        catch (EndOfStreamException)
        {
            reason = "its header is truncated";
            return null;
        }
    }

    private static string ReadChunkId(BinaryReader reader) => new(reader.ReadChars(4));

    private sealed class NaturalFileNameComparer : IComparer<string>
    {
        public static readonly NaturalFileNameComparer Instance = new();

        public int Compare(string? left, string? right)
        {
            if (left is null || right is null)
                return StringComparer.Ordinal.Compare(left, right);
            int x = 0;
            int y = 0;
            while (x < left.Length && y < right.Length)
            {
                if (char.IsAsciiDigit(left[x]) && char.IsAsciiDigit(right[y]))
                {
                    int xStart = x;
                    int yStart = y;
                    while (x < left.Length && char.IsAsciiDigit(left[x])) x++;
                    while (y < right.Length && char.IsAsciiDigit(right[y])) y++;
                    string xDigits = left[xStart..x].TrimStart('0');
                    string yDigits = right[yStart..y].TrimStart('0');
                    int numeric = xDigits.Length.CompareTo(yDigits.Length);
                    if (numeric != 0) return numeric;
                    numeric = StringComparer.Ordinal.Compare(xDigits, yDigits);
                    if (numeric != 0) return numeric;
                    continue;
                }
                int character = char.ToUpperInvariant(left[x++]).CompareTo(char.ToUpperInvariant(right[y++]));
                if (character != 0) return character;
            }
            int length = (left.Length - x).CompareTo(right.Length - y);
            return length != 0 ? length : StringComparer.OrdinalIgnoreCase.Compare(left, right);
        }
    }
}

/// <summary>
/// The one schema-2 voice.json codec, shared by the reader and the writer so a folder round-trips
/// through exactly one shape. The accent is written as the voice's raw two-letter code when it
/// has one (FR) and as the OmniVoice enum word otherwise (us, uk, unknown), so one schema serves
/// both providers' folders and no provider grows a second one.
/// </summary>
internal static class VoicePackageMetadataJson
{
    public static VoicePackageMetadata Parse(byte[] bytes)
    {
        using JsonDocument document = JsonDocument.Parse(bytes);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("The root is not an object.");
        if (!root.TryGetProperty("schema_version", out JsonElement schema)
            || !schema.TryGetInt32(out int version)
            || version is not (1 or 2))
            throw new JsonException("schema_version must be 1 or 2.");
        string provider = RequiredString(root, "provider");
        string name = RequiredString(root, "name");
        string? accent = OptionalString(root, "accent");
        VoiceAccent normalized = MapAccent(accent);
        // A raw two-letter code outside the OmniVoice words stays verbatim through the round trip.
        string? accentCode = accent is { Length: 2 } code
            && normalized == VoiceAccent.Unknown
            && char.IsAsciiLetterUpper(code[0])
            && char.IsAsciiLetterUpper(code[1])
            ? code
            : null;
        return new VoicePackageMetadata(
            version,
            provider,
            name,
            MapGender(OptionalString(root, "gender")),
            normalized,
            OptionalString(root, "note") ?? "",
            accentCode,
            GoldenClipValue(root),
            AgeValue(OptionalString(root, "age")));
    }

    public static byte[] Serialize(VoicePackageMetadata metadata)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema_version", metadata.SchemaVersion);
            writer.WriteString("provider", metadata.Provider);
            writer.WriteString("name", metadata.Name);
            writer.WriteString("gender", GenderWord(metadata.Gender));
            writer.WriteString("accent", metadata.AccentCode ?? AccentWord(metadata.Accent));
            writer.WriteString("note", metadata.Note);
            if (!string.IsNullOrWhiteSpace(metadata.GoldenClip))
                writer.WriteString("golden_clip", metadata.GoldenClip);
            if (!string.IsNullOrWhiteSpace(metadata.Age))
                writer.WriteString("age", metadata.Age);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static string GenderWord(VoiceGender gender) => gender switch
    {
        VoiceGender.Male => "male",
        VoiceGender.Female => "female",
        _ => "unknown",
    };

    private static string AccentWord(VoiceAccent accent) => accent switch
    {
        VoiceAccent.Us => "us",
        VoiceAccent.Uk => "uk",
        _ => "unknown",
    };

    private static string RequiredString(JsonElement root, string property)
    {
        string? value = OptionalString(root, property);
        if (string.IsNullOrWhiteSpace(value))
            throw new JsonException($"{property} is missing.");
        return value;
    }

    private static string? OptionalString(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? AgeValue(string? age)
    {
        string? word = age?.Trim().ToLowerInvariant();
        return word is "child" or "young" or "adult" or "elderly" ? word : null;
    }

    private static string? GoldenClipValue(JsonElement root)
    {
        string? value = OptionalString(root, "golden_clip");
        if (string.IsNullOrWhiteSpace(value)
            || !string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal)
            || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.Contains('/')
            || value.Contains('\\')
            || value.Contains(':'))
            return null;
        return value;
    }

    private static VoiceGender MapGender(string? gender) => gender?.ToLowerInvariant() switch
    {
        "male" => VoiceGender.Male,
        "female" => VoiceGender.Female,
        _ => VoiceGender.Unknown,
    };

    private static VoiceAccent MapAccent(string? accent) => accent?.ToLowerInvariant() switch
    {
        "us" => VoiceAccent.Us,
        "uk" => VoiceAccent.Uk,
        _ => VoiceAccent.Unknown,
    };
}
