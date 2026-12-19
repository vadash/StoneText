using StoneText.App.Persistence;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Persistence;

/// <summary>
/// The file-backed pronunciation lexicon: global and per-book files load as an ordered list,
/// literal entries match whole words by default, provider filters are case-insensitive, regex
/// entries are validated on load, and the content hash is empty for no entries and deterministic
/// for active entries.
/// </summary>
public sealed class PronunciationLexiconTests
{
    private static string DataRoot(string label)
    {
        string dataRoot = Path.Combine(WorkPaths.NewCaseDirectory(label), "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static void WriteGlobal(string dataRoot, string json) =>
        File.WriteAllText(PronunciationLexicon.GlobalPath(dataRoot), json);

    private static void WriteBook(string dataRoot, string stem, string json)
    {
        string path = PronunciationLexicon.BookPath(dataRoot, stem);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    [Fact]
    public void Empty_lexicon_has_no_entries_and_an_empty_hash()
    {
        string dataRoot = DataRoot("pronunciation-empty");

        PronunciationLexicon lexicon = PronunciationLexicon.Load(dataRoot);

        Assert.Equal(PronunciationLexicon.Empty, lexicon);
        Assert.Equal("", lexicon.ContentSha256);
        Assert.Equal(0, lexicon.Count);
        Assert.Equal("Tian Zihao", lexicon.Apply("Tian Zihao"));
    }

    [Fact]
    public void Literal_entries_match_whole_words_only_and_apply_in_order()
    {
        string dataRoot = DataRoot("pronunciation-literal");
        WriteGlobal(
            dataRoot,
            """
            [
              { "pattern": "Tian Zihao", "replacement": "Tee-ahn Zih-how" },
              { "pattern": "Tee-ahn", "replacement": "Tee-ann" }
            ]
            """);

        PronunciationLexicon lexicon = PronunciationLexicon.Load(dataRoot);

        Assert.Equal(2, lexicon.Count);
        Assert.Equal(
            "Tee-ann Zih-how met Tee-ann Zih-how's brother and Tian Zihaos.",
            lexicon.Apply("Tian Zihao met Tian Zihao's brother and Tian Zihaos."));
        Assert.Equal("tian zihao", lexicon.Apply("tian zihao"));
    }

    [Fact]
    public void Case_insensitive_and_provider_filtered_entries_respect_their_scope()
    {
        string dataRoot = DataRoot("pronunciation-scope");
        WriteGlobal(
            dataRoot,
            """
            [
              { "pattern": "tian", "replacement": "Tee", "case_sensitive": false },
              { "pattern": "Zihao", "replacement": "[Z IY1 HH AW2]", "provider": "omnivoice" },
              { "pattern": "Zihao", "replacement": "Zee-how", "provider": "EDGE" }
            ]
            """);

        PronunciationLexicon lexicon = PronunciationLexicon.Load(dataRoot);

        Assert.Equal("Tee [Z IY1 HH AW2]", lexicon.Apply("tian Zihao", "OmniVoice"));
        Assert.Equal("Tee Zee-how", lexicon.Apply("tian Zihao", "edge"));
        Assert.Equal("Tee Zihao", lexicon.Apply("tian Zihao", "phonon"));
        Assert.Equal("Tee [Z IY1 HH AW2]", lexicon.Apply("TIAN Zihao", "omnivoice"));
    }

    [Fact]
    public void Regex_entries_support_groups_and_reject_invalid_patterns_on_load()
    {
        string dataRoot = DataRoot("pronunciation-regex");
        WriteGlobal(
            dataRoot,
            """
            [
              { "pattern": "\\b(\\w+)ville\\b", "replacement": "$1 town", "regex": true, "case_sensitive": false }
            ]
            """);

        PronunciationLexicon lexicon = PronunciationLexicon.Load(dataRoot);

        Assert.Equal("Springfield town", lexicon.Apply("Springfieldville"));
        Assert.Equal("springfield town", lexicon.Apply("springfieldville"));

        WriteGlobal(
            dataRoot,
            """
            [
              { "pattern": "[unclosed", "replacement": "x", "regex": true }
            ]
            """);

        Exception failure = Assert.ThrowsAny<Exception>(() => PronunciationLexicon.Load(dataRoot));
        Assert.Contains("regex", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[unclosed", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Per_book_entries_override_global_entries_and_missing_book_file_uses_global()
    {
        string dataRoot = DataRoot("pronunciation-book");
        WriteGlobal(
            dataRoot,
            """
            [
              { "pattern": "Tian", "replacement": "Global Tian" },
              { "pattern": "Zihao", "replacement": "Zee-how" }
            ]
            """);
        WriteBook(
            dataRoot,
            "ready",
            """
            [
              { "pattern": "Tian", "replacement": "Book Tian" }
            ]
            """);

        PronunciationLexicon withBook = PronunciationLexicon.LoadForBook(dataRoot, "ready");
        PronunciationLexicon otherBook = PronunciationLexicon.LoadForBook(dataRoot, "other");
        PronunciationLexicon globalOnly = PronunciationLexicon.Load(dataRoot);

        Assert.Equal("Book Tian Zee-how", withBook.Apply("Tian Zihao"));
        Assert.Equal("Global Tian Zee-how", otherBook.Apply("Tian Zihao"));
        Assert.Equal("Global Tian Zee-how", globalOnly.Apply("Tian Zihao"));
        Assert.NotEqual(globalOnly.ContentSha256, withBook.ContentSha256);
    }

    [Fact]
    public void Content_hash_is_deterministic_for_equivalent_files_and_changes_with_entries()
    {
        string firstRoot = DataRoot("pronunciation-hash-a");
        string secondRoot = DataRoot("pronunciation-hash-b");
        const string compact =
            """[{"pattern":"Tian","replacement":"Tee","regex":false,"case_sensitive":true,"provider":null}]""";
        const string spaced =
            """
            [
              {
                "pattern": "Tian",
                "replacement": "Tee",
                "regex": false,
                "case_sensitive": true,
                "provider": null
              }
            ]
            """;
        WriteGlobal(firstRoot, compact);
        WriteGlobal(secondRoot, spaced);

        PronunciationLexicon first = PronunciationLexicon.Load(firstRoot);
        PronunciationLexicon second = PronunciationLexicon.Load(secondRoot);

        Assert.Equal(first.ContentSha256, second.ContentSha256);
        Assert.Equal(64, first.ContentSha256.Length);
        Assert.Matches("^[0-9a-f]{64}$", first.ContentSha256);

        WriteGlobal(secondRoot, compact.Replace("Tee", "Tay", StringComparison.Ordinal));
        Assert.NotEqual(first.ContentSha256, PronunciationLexicon.Load(secondRoot).ContentSha256);
    }
}
