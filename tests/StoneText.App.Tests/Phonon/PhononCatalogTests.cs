using System.Text;
using StoneText.App.Phonon;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Phonon;

/// <summary>
/// The catalogue is a pinned local JSONL file: only English rows that name a gender become
/// voices, the accent comes from the locale, and a persona row (no gender, locale
/// "characters") never does, because it is not a voice a book role can be cast to. A local
/// catalogue has no upstream that could have moved, so a read is the file itself and never a
/// freshness verdict.
/// </summary>
public sealed class PhononCatalogTests
{
    private const string SourceRevision = "sha256:pinned-catalog";

    [Fact]
    public void Only_gendered_english_rows_survive_with_their_locale_accent()
    {
        string path = WriteCatalog(
            Row("us-female", "en", "en-us", "female"),
            Row("us-male", "en", "en-us", "male"),
            Row("gb-female", "en", "en-gb", "female"),
            Row("gb-male", "en", "en-gb", "male"),
            Row("au-female", "en", "en-au", "female"),
            Row("es-female", "es", "es-es", "female"),
            Row("persona", "en", "characters", gender: null),
            Row("ungendered", "en", "en-us", gender: null));

        TtsCatalogResult catalog = PhononCatalog.Read(path, SourceRevision);

        Assert.Equal(
            ["au-female", "gb-female", "gb-male", "us-female", "us-male"],
            catalog.Records.Select(record => record.Reference.VoiceId).Order(StringComparer.Ordinal));
        Assert.All(catalog.Records, record => Assert.Equal(PhononProvider.ProviderId, record.Reference.Provider));
        Assert.All(catalog.Records, record => Assert.True(record.BuiltIn));
        Assert.All(catalog.Records, record => Assert.True(record.Available));
        Assert.All(catalog.Records, record => Assert.Null(record.ProblemReason));
        Assert.All(catalog.Records, record => Assert.Equal(SourceRevision, record.SourceRevision));

        Assert.Equal(VoiceGender.Female, Record(catalog, "us-female").Gender);
        Assert.Equal(VoiceAccent.Us, Record(catalog, "us-female").Accent);
        Assert.Equal(VoiceGender.Male, Record(catalog, "us-male").Gender);
        Assert.Equal(VoiceAccent.Us, Record(catalog, "us-male").Accent);
        Assert.Equal(VoiceGender.Female, Record(catalog, "gb-female").Gender);
        Assert.Equal(VoiceAccent.Uk, Record(catalog, "gb-female").Accent);
        Assert.Equal(VoiceGender.Male, Record(catalog, "gb-male").Gender);
        Assert.Equal(VoiceAccent.Uk, Record(catalog, "gb-male").Accent);
        // An English locale that is neither en-US nor en-GB keeps an unknown accent, never a guess.
        Assert.Equal(VoiceAccent.Unknown, Record(catalog, "au-female").Accent);

        Assert.Equal("Zoey", Record(catalog, "us-female").DisplayName);
        Assert.Equal("A description of us-female.", Record(catalog, "us-female").Description);
    }

    [Fact]
    public void A_second_read_of_the_same_file_agrees_with_the_first()
    {
        string path = WriteCatalog(Row("us-female", "en", "en-us", "female"));

        TtsCatalogResult first = PhononCatalog.Read(path, SourceRevision);
        TtsCatalogResult second = PhononCatalog.Read(path, SourceRevision);

        Assert.Equal(first.Records, second.Records);
        Assert.Equal(SourceRevision, first.SourceRevision);
        Assert.Equal(SourceRevision, second.SourceRevision);
        Assert.Equal(File.GetLastWriteTimeUtc(path), first.RetrievedAt.UtcDateTime);
    }

    [Fact]
    public void An_empty_but_present_catalogue_reads_as_no_voices()
    {
        string path = WriteCatalog();

        TtsCatalogResult catalog = PhononCatalog.Read(path, SourceRevision);

        Assert.Empty(catalog.Records);
        Assert.Equal(SourceRevision, catalog.SourceRevision);
    }

    [Fact]
    public void A_row_without_a_voice_id_or_filename_is_not_a_voice()
    {
        string path = WriteCatalog(
            """{"name": "Nameless", "language": "en", "locale": "en-us", "gender": "female"}""",
            """{"voice_id": "partial", "language": "en", "locale": "en-us", "gender": "female"}""",
            Row("complete", "en", "en-us", "female"));

        TtsCatalogResult catalog = PhononCatalog.Read(path, SourceRevision);

        Assert.Equal(["complete"], catalog.Records.Select(record => record.Reference.VoiceId));
    }

    internal static string WriteCatalog(params string[] rows)
    {
        string directory = WorkPaths.NewCaseDirectory("phonon-catalog");
        string path = Path.Combine(directory, "voices.jsonl");
        File.WriteAllText(
            path,
            string.Join('\n', rows) + (rows.Length > 0 ? "\n" : ""),
            new UTF8Encoding(false));
        return path;
    }

    internal static string Row(string voiceId, string language, string locale, string? gender) =>
        $$"""
        {"filename": "voices/{{voiceId}}.safetensors", "name": "Zoey", "voice_id": "{{voiceId}}", "language": "{{language}}", "locale": "{{locale}}", "gender": {{(gender is null ? "null" : $"\"{gender}\"")}}, "age": "Adult", "description": "A description of {{voiceId}}."}
        """;

    private static VoiceCatalogRecord Record(TtsCatalogResult catalog, string voiceId) =>
        catalog.Records.Single(record => record.Reference.VoiceId == voiceId);
}
