using System.Text;
using System.Text.Json;
using StoneText.App.Speech;

namespace StoneText.App.Phonon;

/// <summary>
/// Reads the pinned Phonon catalogue, a JSONL file of voice rows shipped with the runtime. Only the
/// rows a book role can be cast to become voices: English rows that name a gender. A persona row
/// has no gender and carries the locale "characters", so it is a character prompt rather than a
/// voice and never appears here. The catalogue is local and immutable, so it never goes stale and
/// no refresh can improve it.
/// </summary>
internal static class PhononCatalog
{
    public static TtsCatalogResult Read(string catalogPath, string sourceRevision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogPath);
        ArgumentNullException.ThrowIfNull(sourceRevision);

        var records = new List<VoiceCatalogRecord>();
        using var reader = new StreamReader(catalogPath, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            VoiceCatalogRecord? record = Normalize(line, sourceRevision);
            if (record is not null)
                records.Add(record);
        }
        return new TtsCatalogResult(
            records, sourceRevision, new DateTimeOffset(File.GetLastWriteTimeUtc(catalogPath), TimeSpan.Zero));
    }

    /// <summary>
    /// One row as a castable voice, or null when the row is not one. A malformed row is skipped
    /// rather than failing the read: one bad line in a pinned file must not hide the other voices.
    /// </summary>
    private static VoiceCatalogRecord? Normalize(string line, string sourceRevision)
    {
        JsonElement row;
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            row = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
        if (row.ValueKind != JsonValueKind.Object)
            return null;

        string? voiceId = OptionalString(row, "voice_id");
        // ptts finds a voice's weights through the row's own filename, so a row without one names
        // no asset at all and cannot become a castable voice even with an id.
        string? fileName = OptionalString(row, "filename");
        if (string.IsNullOrEmpty(voiceId) || string.IsNullOrEmpty(fileName))
            return null;
        if (!string.Equals(OptionalString(row, "language"), "en", StringComparison.Ordinal))
            return null;
        string? locale = OptionalString(row, "locale");
        if (string.Equals(locale, "characters", StringComparison.Ordinal))
            return null;
        VoiceGender gender = OptionalString(row, "gender") switch
        {
            "female" => VoiceGender.Female,
            "male" => VoiceGender.Male,
            _ => VoiceGender.Unknown,
        };
        if (gender == VoiceGender.Unknown)
            return null;

        return new VoiceCatalogRecord(
            new VoiceReference(PhononProvider.ProviderId, voiceId),
            BuiltIn: true,
            DisplayName: OptionalString(row, "name") ?? voiceId,
            Description: OptionalString(row, "description"),
            gender,
            Accent: locale switch
            {
                "en-us" => VoiceAccent.Us,
                "en-gb" => VoiceAccent.Uk,
                _ => VoiceAccent.Unknown,
            },
            sourceRevision,
            Available: true,
            ProblemReason: null);
    }

    private static string? OptionalString(JsonElement row, string property) =>
        row.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
