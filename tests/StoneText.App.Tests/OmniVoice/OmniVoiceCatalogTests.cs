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
    public void The_pinned_catalog_reads_eight_designed_voices_in_catalog_order()
    {
        string path = Path.Combine(WorkPaths.RepoRoot, "workers", "omnivoice", "catalog.jsonl");

        TtsCatalogResult catalog = OmniVoiceCatalog.Read(path);

        Assert.Equal(8, catalog.Records.Count);
        Assert.Equal(
            [
                "stone-elowen",
                "stone-maren",
                "stone-iris",
                "stone-tamsin",
                "stone-edmund",
                "stone-callum",
                "stone-jasper",
                "stone-silas",
            ],
            catalog.Records.Select(record => record.Reference.VoiceId).ToArray());
        Assert.Equal("sha256:" + AtomicFile.Sha256HexOfFile(path), catalog.SourceRevision);
        Assert.All(catalog.Records, record =>
        {
            Assert.Equal(new VoiceReference("omnivoice", record.Reference.VoiceId), record.Reference);
            Assert.True(record.BuiltIn);
            Assert.True(record.Available);
            Assert.Null(record.ProblemReason);
            Assert.Null(record.Description);
            Assert.Equal(catalog.SourceRevision, record.SourceRevision);
        });

        VoiceCatalogRecord elowen = catalog.Records[0];
        Assert.Equal("Elowen", elowen.DisplayName);
        Assert.Equal(VoiceGender.Female, elowen.Gender);
        Assert.Equal(VoiceAccent.Uk, elowen.Accent);
        VoiceCatalogRecord callum = catalog.Records[5];
        Assert.Equal("Callum", callum.DisplayName);
        Assert.Equal(VoiceGender.Male, callum.Gender);
        Assert.Equal(VoiceAccent.Us, callum.Accent);
    }

    [Fact]
    public void Every_pinned_row_carries_its_own_design_specification()
    {
        string path = Path.Combine(WorkPaths.RepoRoot, "workers", "omnivoice", "catalog.jsonl");

        IReadOnlyList<OmniVoiceDesignRow> rows = OmniVoiceCatalog.ReadRows(path);

        Assert.Equal(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["stone-elowen"] = "female, low pitch, british accent",
                ["stone-maren"] = "female, moderate pitch, american accent",
                ["stone-iris"] = "female, high pitch, british accent",
                ["stone-tamsin"] = "female, young adult, american accent",
                ["stone-edmund"] = "male, low pitch, british accent",
                ["stone-callum"] = "male, very low pitch, american accent",
                ["stone-jasper"] = "male, moderate pitch, british accent",
                ["stone-silas"] = "male, middle-aged, american accent",
            },
            rows.ToDictionary(row => row.VoiceId, row => row.Design, StringComparer.Ordinal));
        // A display name is our metadata and never restates the design string.
        Assert.All(rows, row => Assert.DoesNotContain("pitch", row.DisplayName, StringComparison.OrdinalIgnoreCase));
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
