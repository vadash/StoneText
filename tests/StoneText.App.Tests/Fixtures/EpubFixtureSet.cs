using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StoneText.App.Tests.Infrastructure;

namespace StoneText.App.Tests.Fixtures;

/// <summary>
/// The committed smoke fixture books. The desktop smoke imports these committed bytes and never
/// authors an EPUB at run time or touches the network, so the set is generated once here and
/// guarded by <see cref="EpubFixtureGeneratorTests"/>.
/// </summary>
internal static class EpubFixtureSet
{
    internal const string RelativeDirectory = "tests/fixtures/epub";

    internal static string CommittedDirectory => Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "epub");

    internal static IReadOnlyList<string> FileNames { get; } =
        ["fixture.epub", "alice-tome1.epub", "casting-automatic.epub", "chapter-scale.epub"];

    internal const string DescriptorFileName = "fixtures.json";

    private const string RegenerationInstructions =
        "regenerate with STONETEXT_REGENERATE_EPUB_FIXTURES=1 and dotnet test "
        + "tests/StoneText.App.Tests --filter FullyQualifiedName~EpubFixtureGeneratorTests";

    private static readonly JsonSerializerOptions DescriptorOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Writes the four committed smoke fixture EPUBs and their descriptor into
    /// <paramref name="directory"/>, creating it if needed. The books are the smoke's fixed import
    /// payloads: the desktop smoke reads these committed bytes and never authors an EPUB or uses
    /// the network. Regeneration command: <c>$env:STONETEXT_REGENERATE_EPUB_FIXTURES='1'; dotnet
    /// test tests/StoneText.App.Tests --filter FullyQualifiedName~EpubFixtureGeneratorTests</c>
    /// (then unset the variable and rerun to prove byte equality).
    /// </summary>
    internal static void WriteAll(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (string fileName in FileNames)
        {
            string existing = Path.Combine(directory, fileName);
            if (File.Exists(existing))
                File.Delete(existing);
        }

        var books = new JsonObject();

        // fixture.epub: twelve synthetic chapters whose spine is reversed, so a smoke check that
        // silently sorted by filename or trusted the default (already reversed) order fails.
        string[] fixtureTexts = [.. Enumerable.Range(1, 12).Select(_ => "Body text.")];
        var fixture = EpubBuilder.Book()
            .WithMetadata("Smoke Fixture", "urn:uuid:00000000-0000-0000-0000-000000000002");
        for (int index = 1; index <= 12; index++)
            fixture.AddChapterParagraphs($"Text/ch{index:00}.xhtml", $"Chapter {index}", [fixtureTexts[index - 1]]);
        fixture.SetSpineOrder(
            ["Text/ch12.xhtml", "Text/ch11.xhtml", "Text/ch10.xhtml", "Text/ch09.xhtml",
             "Text/ch08.xhtml", "Text/ch07.xhtml", "Text/ch06.xhtml", "Text/ch05.xhtml",
             "Text/ch04.xhtml", "Text/ch03.xhtml", "Text/ch02.xhtml", "Text/ch01.xhtml"]);
        string fixturePath = fixture.Build(directory, "fixture.epub");
        books["fixture.epub"] = Describe(
            fixturePath,
            "Smoke Fixture",
            "urn:uuid:00000000-0000-0000-0000-000000000002",
            12,
            fixtureTexts,
            "synthetic 12-chapter book with a reversed spine, authored by "
            + "tests/StoneText.App.Tests/Fixtures/EpubFixtureSet.cs");

        // alice-tome1.epub: real public-domain prose, chapters 1-2 only, authored from the
        // committed source text so the payload stays reviewable and the analysis stays meaningful.
        IReadOnlyList<IReadOnlyList<string>> aliceChapters = ReadAliceChapters();
        var alice = EpubBuilder.Book()
            .WithMetadata("Alice's Adventures in Wonderland", "urn:uuid:c64a5eba-2f70-4f42-a3e1-alice0000011");
        for (int index = 0; index < aliceChapters.Count; index++)
            alice.AddChapterParagraphs($"Text/ch{index + 1:00}.xhtml", $"Chapter {index + 1}", aliceChapters[index]);
        // Natural spine order: the analysis scenarios read the first spine chapter as chapter 1 and
        // toggle the second row, so the payload order is part of the fixture contract.
        alice.SetSpineOrder(["Text/ch01.xhtml", "Text/ch02.xhtml"]);
        string alicePath = alice.Build(directory, "alice-tome1.epub");
        books["alice-tome1.epub"] = Describe(
            alicePath,
            "Alice's Adventures in Wonderland",
            "urn:uuid:c64a5eba-2f70-4f42-a3e1-alice0000011",
            aliceChapters.Count,
            aliceChapters.SelectMany(chapter => chapter),
            "Alice's Adventures in Wonderland, Project Gutenberg ebook #11 (public domain); "
            + "analysis payload is chapters 1-2, committed as tests/fixtures/epub/sources/alice-tome1",
            excludedChapterProbe: ExcludedChapterProbe(aliceChapters[1]));

        // casting-automatic.epub: engineered dialogue so character detection and adjacency have
        // known expected answers, including one unattributed quote and narration between quotes.
        string[][] castingChapters =
        [
            [
                "Ella said, \"The tide came in early this morning.\"",
                "\"Then we launch before dawn,\" Marcus said.",
                "Ella said, \"The nets are still drying on the pier.\"",
                "\"We will fetch them together,\" Marcus said.",
                "Ella said, \"The wind will rise before noon.\"",
                "\"The forecast always scares the calm water,\" Marcus said.",
                "Ella said, \"Promise me the boat stays close to shore.\"",
                "\"It stays close to shore,\" Marcus said.",
            ],
            [
                "Ella said, \"The storm missed the cove entirely.\"",
                "\"The storm missed nothing,\" Marcus said.",
                "\"The gulls are louder than the rain ever was.\"",
                "Ella laughed and shook the salt from her hair, and the morning felt ordinary again.",
                "\"Ordinary is a gift after a storm,\" Ella said.",
                "\"Then let us keep the whole day,\" Marcus said.",
            ],
        ];
        var casting = EpubBuilder.Book()
            .WithMetadata("The Harbor Light", "urn:uuid:0c45e1a2-7d30-4f5e-9a6b-c4a7aa021021");
        for (int index = 0; index < castingChapters.Length; index++)
            casting.AddChapterParagraphs($"Text/ch{index + 1:00}.xhtml", $"Chapter {index + 1}", castingChapters[index]);
        casting.SetSpineOrder(["Text/ch01.xhtml", "Text/ch02.xhtml"]);
        string castingPath = casting.Build(directory, "casting-automatic.epub");
        books["casting-automatic.epub"] = Describe(
            castingPath,
            "The Harbor Light",
            "urn:uuid:0c45e1a2-7d30-4f5e-9a6b-c4a7aa021021",
            castingChapters.Length,
            castingChapters.SelectMany(chapter => chapter),
            "synthetic two-character dialogue engineered for known adjacency: alternating attributed "
            + "exchanges, one unattributed quote, one narration sentence between quotes",
            characters: "Ella, Marcus");

        // chapter-scale.epub: 500 synthetic chapters in natural spine order, so the Book screen
        // receives a list long enough to prove it is bounded and virtualized. The smoke imports it
        // through the real picker and counts the realized rows instead of trusting a layout claim.
        string[] scaleHrefs = [.. Enumerable.Range(1, 500).Select(index => $"Text/ch{index:000}.xhtml")];
        string[] scaleTexts = [.. Enumerable.Range(1, 500).Select(_ => "Body text.")];
        var scale = EpubBuilder.Book()
            .WithMetadata("Chapter Scale", "urn:uuid:00000000-0000-0000-0000-000000000500");
        for (int index = 0; index < scaleHrefs.Length; index++)
            scale.AddChapterParagraphs(scaleHrefs[index], $"Chapter {index + 1}", [scaleTexts[index]]);
        scale.SetSpineOrder(scaleHrefs);
        string scalePath = scale.Build(directory, "chapter-scale.epub");
        books["chapter-scale.epub"] = Describe(
            scalePath,
            "Chapter Scale",
            "urn:uuid:00000000-0000-0000-0000-000000000500",
            scaleHrefs.Length,
            scaleTexts,
            "synthetic 500-chapter book that proves the bounded virtualized chapter list, authored "
            + "by tests/StoneText.App.Tests/Fixtures/EpubFixtureSet.cs");

        var descriptor = new JsonObject
        {
            ["note"] = "Generated by tests/StoneText.App.Tests/Fixtures/EpubFixtureSet.cs; " + RegenerationInstructions,
            ["books"] = books,
        };
        // The writer's indentation newline is platform-dependent; the committed descriptor is LF.
        string json = descriptor.ToJsonString(DescriptorOptions)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        File.WriteAllText(Path.Combine(directory, DescriptorFileName), json + "\n", Utf8NoBom);
    }

    private static IReadOnlyList<IReadOnlyList<string>> ReadAliceChapters()
    {
        string sourceDirectory = Path.Combine(CommittedDirectory, "sources", "alice-tome1");
        return [ReadParagraphs(Path.Combine(sourceDirectory, "ch01.txt")), ReadParagraphs(Path.Combine(sourceDirectory, "ch02.txt"))];
    }

    private static IReadOnlyList<string> ReadParagraphs(string path)
    {
        string normalized = File.ReadAllText(path)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        return
        [
            .. Regex.Split(normalized, "\n\n+")
                .Select(block => block.Trim())
                .Where(block => block.Length > 0),
        ];
    }

    /// <summary>
    /// The old smoke's provenance probe for its excluded-chapter check: the first paragraph of the
    /// chapter that must be absent from the analysis payload, whitespace-collapsed and truncated.
    /// </summary>
    private static string ExcludedChapterProbe(IReadOnlyList<string> paragraphs)
    {
        string collapsed = Regex.Replace(paragraphs[0], @"\s+", " ").Trim();
        return collapsed.Length <= 60 ? collapsed : collapsed[..60];
    }

    private static JsonObject Describe(
        string path,
        string title,
        string identifier,
        int chapters,
        IEnumerable<string> texts,
        string provenance,
        string? excludedChapterProbe = null,
        string? characters = null)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var entry = new JsonObject
        {
            ["title"] = title,
            ["identifier"] = identifier,
            ["chapters"] = chapters,
            ["words"] = Regex.Count(string.Join(' ', texts), @"\S+"),
            ["bytes"] = bytes.LongLength,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            ["provenance"] = provenance,
        };
        if (excludedChapterProbe is not null)
            entry["excludedChapterProbe"] = excludedChapterProbe;
        if (characters is not null)
            entry["characters"] = characters;
        return entry;
    }
}
