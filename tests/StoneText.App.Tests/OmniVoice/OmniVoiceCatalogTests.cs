using System.Text;
using System.Text.Json;
using StoneText.App.OmniVoice;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The pinned OmniVoice catalog is a strict JSONL file: every row must name its voice, metadata,
/// and design specification, and one bad row fails the whole read by name because a pinned file
/// either describes every voice or the bundle is broken. The design string is the provider fact;
/// the display name, gender, and accent are our metadata and never gate the design.
/// </summary>
public sealed class OmniVoiceCatalogTests
{
    private const string VoiceId = "stone-elowen";
    private const string Design = "female, low pitch, british accent";

    [Fact]
    public void The_pinned_catalog_is_a_complete_designed_voice_artifact()
    {
        string path = Path.Combine(WorkPaths.RepoRoot, "workers", "omnivoice", "catalog.jsonl");

        IReadOnlyList<OmniVoiceDesignRow> rows = OmniVoiceCatalog.ReadRows(path);
        TtsCatalogResult catalog = OmniVoiceCatalog.Read(path);

        Assert.NotEmpty(rows);
        Assert.NotEmpty(catalog.Records);
        Assert.Equal(rows.Count, catalog.Records.Count);
        Assert.All(rows, row =>
        {
            Assert.False(string.IsNullOrWhiteSpace(row.VoiceId));
            Assert.False(string.IsNullOrWhiteSpace(row.Design));
        });
        Assert.Equal(rows.Count, rows.Select(row => row.VoiceId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            catalog.Records.Count,
            catalog.Records.Select(record => record.Reference.VoiceId).Distinct(StringComparer.Ordinal).Count());

        string revision = "sha256:" + AtomicFile.Sha256HexOfFile(path);
        Assert.Equal(revision, catalog.SourceRevision);
        Assert.All(catalog.Records, record =>
        {
            Assert.False(string.IsNullOrWhiteSpace(record.Reference.VoiceId));
            Assert.Equal(new VoiceReference("omnivoice", record.Reference.VoiceId), record.Reference);
            Assert.True(record.BuiltIn);
            Assert.True(record.Available);
            Assert.Null(record.ProblemReason);
            Assert.Equal(catalog.SourceRevision, record.SourceRevision);
        });
    }

    [Fact]
    public void A_description_is_carried_only_when_the_row_has_one()
    {
        string path = WriteCatalog(
            Row(description: "A warm narrator."),
            Row(voiceId: "stone-maren", name: "Maren", locale: "en-us"));

        TtsCatalogResult catalog = OmniVoiceCatalog.Read(path);

        Assert.Equal("A warm narrator.", catalog.Records[0].Description);
        Assert.Null(catalog.Records[1].Description);
    }

    [Fact]
    public void A_missing_catalog_fails_by_name_with_its_path()
    {
        string path = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-catalog-missing"), "catalog.jsonl");

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.Read(path));

        Assert.Equal(TtsFailureKind.WorkerReported, failure.Kind);
        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_invalid_json_line_fails_by_name_with_its_line_number()
    {
        string path = WriteCatalog(Row(), "{ this is not json");

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.Read(path));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
        Assert.Contains("line 2", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("voice_id")]
    [InlineData("design")]
    [InlineData("language")]
    public void A_missing_required_field_fails_by_name_with_its_line_number(string field)
    {
        string path = WriteCatalog(Row(omittedField: field));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.Read(path));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
        Assert.Contains("line 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains(field, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_blank_required_field_is_as_broken_as_a_missing_one()
    {
        string path = WriteCatalog(Row(name: "   "));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.Read(path));

        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
        Assert.Contains("line 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("name", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("female", "en-au")]
    [InlineData("female", "en")]
    [InlineData("nonbinary", "en-us")]
    public void An_unknown_gender_or_locale_fails_by_name_with_its_line_number(string gender, string locale)
    {
        string path = WriteCatalog(Row(gender: gender, locale: locale));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.Read(path));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
        Assert.Contains("line 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? gender : locale, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_non_english_language_fails_by_name_with_its_line_number()
    {
        string path = WriteCatalog(Row(language: "de"));

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.Read(path));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
        Assert.Contains("line 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("de", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_duplicate_voice_id_fails_by_name_with_its_line_number()
    {
        string path = WriteCatalog(Row(), Row());

        TtsFailedException failure = Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.Read(path));

        Assert.Equal(TtsFailureCategory.ProviderUnavailable, failure.Category);
        Assert.Contains(path, failure.Message, StringComparison.Ordinal);
        Assert.Contains("line 2", failure.Message, StringComparison.Ordinal);
        Assert.Contains(VoiceId, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadRows_reuses_parsed_rows_until_the_catalog_file_changes()
    {
        string path = WriteCatalog(Row(description: "First."));
        IReadOnlyList<OmniVoiceDesignRow> first = OmniVoiceCatalog.ReadRows(path);
        Assert.Equal("First.", Assert.Single(first).Description);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            IReadOnlyList<OmniVoiceDesignRow> second = OmniVoiceCatalog.ReadRows(path);
            Assert.Equal(first, second);
            Assert.Equal("First.", Assert.Single(second).Description);
        }

        File.WriteAllText(
            path,
            Row(voiceId: "stone-maren", name: "Maren", description: "Second.") + "\n",
            new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        OmniVoiceDesignRow changed = Assert.Single(OmniVoiceCatalog.ReadRows(path));
        Assert.Equal("stone-maren", changed.VoiceId);
        Assert.Equal("Second.", changed.Description);
    }

    [Fact]
    public void ReadRows_reparses_a_same_length_edit_after_the_timestamp_changes()
    {
        string path = WriteCatalog(Row(description: "First."));
        File.SetLastWriteTimeUtc(path, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("First.", Assert.Single(OmniVoiceCatalog.ReadRows(path)).Description);

        File.WriteAllText(path, Row(description: "Other.") + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, new DateTime(2030, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal("Other.", Assert.Single(OmniVoiceCatalog.ReadRows(path)).Description);
    }

    [Fact]
    public void ReadRows_does_not_cache_a_missing_or_malformed_catalog()
    {
        string path = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-catalog-recovery"), "catalog.jsonl");
        Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.ReadRows(path));

        File.WriteAllText(path, Row() + "\n", new UTF8Encoding(false));
        Assert.Equal(VoiceId, Assert.Single(OmniVoiceCatalog.ReadRows(path)).VoiceId);

        File.WriteAllText(path, "{ broken\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Assert.Throws<TtsFailedException>(() => OmniVoiceCatalog.ReadRows(path));

        File.WriteAllText(path, Row(name: "Fixed") + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, new DateTime(2030, 1, 3, 3, 4, 5, DateTimeKind.Utc));
        Assert.Equal("Fixed", Assert.Single(OmniVoiceCatalog.ReadRows(path)).DisplayName);
    }

    private static string WriteCatalog(params string[] rows)
    {
        string path = Path.Combine(WorkPaths.NewCaseDirectory("omnivoice-catalog"), "catalog.jsonl");
        File.WriteAllText(path, string.Join("\n", rows) + "\n", new UTF8Encoding(false));
        return path;
    }

    private static string Row(
        string voiceId = VoiceId,
        string name = "Elowen",
        string gender = "female",
        string locale = "en-gb",
        string language = "en",
        string design = Design,
        string? description = null,
        string? omittedField = null)
    {
        var fields = new List<string>();
        void Add(string key, string? value)
        {
            if (key != omittedField && value is not null)
                fields.Add($"\"{key}\":{JsonSerializer.Serialize(value)}");
        }
        Add("voice_id", voiceId);
        Add("name", name);
        Add("gender", gender);
        Add("locale", locale);
        Add("language", language);
        Add("design", design);
        Add("description", description);
        return "{" + string.Join(",", fields) + "}";
    }
}
