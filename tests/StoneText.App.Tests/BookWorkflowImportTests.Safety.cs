using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Hostile or broken input: source names and archive paths that must not escape, external XML
/// resources, corrupt containers, and failures that name the offending path.
/// </summary>
public sealed partial class BookWorkflowImportTests
{
    [Fact]
    public void Import_leaves_source_and_unrelated_paths_untouched()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("protected");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/ch.xhtml", "Body").Build(caseDirectory, "book.epub");
        string unrelated = Path.Combine(dataRoot, "unrelated.txt");
        File.WriteAllText(unrelated, "user data");
        byte[] epubHash = Sha256(epub);
        string config = Path.Combine(caseDirectory, "config.json");
        File.WriteAllText(config, "{}");

        BookWorkflowFixture.Imported(epub, dataRoot);

        Assert.Equal(epubHash, Sha256(epub));
        Assert.Equal("user data", File.ReadAllText(unrelated));
        Assert.Equal("{}", File.ReadAllText(config));
    }

    [Fact]
    public void Hostile_source_file_names_produce_safe_stems()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("hn");
        string dataRoot = CreateDataRoot(caseDirectory);

        string longEmoji = Repeat("\U0001F600", 82);
        string longEpub = Path.Combine(caseDirectory, longEmoji + ".epub");
        File.Copy(
            EpubBuilder.Book().AddChapter("Text/ch.xhtml", "Body").Build(caseDirectory, "seed.epub"),
            longEpub);
        ImportResult longResult = BookWorkflowFixture.Open(dataRoot).Import(longEpub);
        Assert.Equal(80, longResult.BookStem.EnumerateRunes().Count());
        Assert.Equal(Repeat("\U0001F600", 80), longResult.BookStem);

        string spacedEpub = Path.Combine(caseDirectory, "my book . . .epub");
        File.Copy(longEpub, spacedEpub);
        ImportResult spacedResult = BookWorkflowFixture.Open(dataRoot).Import(spacedEpub);
        Assert.Equal("my book", spacedResult.BookStem);
        Assert.Equal("my book . . .epub", spacedResult.OriginalFileName);
    }

    [Fact]
    public void Malicious_archive_paths_are_rejected()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("evil-paths");

        string[][] evilEntries =
        [
            ["../escape.txt"],
            ["a/../../escape2.txt"],
            ["C:/evil.txt"],
            ["x/..\\..\\escape3.txt"],
        ];
        foreach (string[] entry in evilEntries)
        {
            string dataRootForCase = CreateDataRoot(Path.Combine(caseDirectory, entry[0].Replace('/', '_').Replace('\\', '_').Replace(':', '_')));
            string epub = EpubBuilder.Book()
                .AddChapter("Text/ch.xhtml", "Body")
                .AddRawEntry(entry[0], "evil")
                .Build(caseDirectory, $"evil-{Guid.NewGuid():N}.epub");
            var workflow = BookWorkflowFixture.Open(dataRootForCase);

            ImportFailedException failure = Assert.Throws<ImportFailedException>(() => workflow.Import(epub));
            Assert.Contains(entry[0], failure.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(dataRootForCase, "escape.txt")));
            Assert.False(File.Exists(Path.Combine(dataRootForCase, "escape2.txt")));
            Assert.False(File.Exists(Path.Combine(dataRootForCase, "escape3.txt")));
        }
    }

    [Fact]
    public void External_xml_resources_are_rejected()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("external-xml");
        string dataRoot = CreateDataRoot(caseDirectory);
        string document =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE html [ <!ENTITY stolen SYSTEM "file:///C:/Windows/win.ini"> ]>
            <html xmlns="http://www.w3.org/1999/xhtml"><body><p>&stolen;</p></body></html>
            """;
        string epub = EpubBuilder.Book()
            .AddRawDocument("Text/evil.xhtml", document)
            .SetSpineOrder("Text/evil.xhtml")
            .Build(caseDirectory, "evil.epub");

        ImportFailedException failure = Assert.Throws<ImportFailedException>(() => BookWorkflowFixture.Open(dataRoot).Import(epub));
        Assert.Contains("Text/evil.xhtml", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupt_non_epub_missing_spine_and_zero_xhtml_fail_visibly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("bad-archives");
        string corrupt = Path.Combine(caseDirectory, "corrupt.epub");
        File.WriteAllBytes(corrupt, "this is not a zip archive"u8.ToArray());

        ImportFailedException corruptFailure = Assert.Throws<ImportFailedException>(
            () => BookWorkflowFixture.Open(CreateDataRoot(caseDirectory)).Import(corrupt));
        Assert.Contains(corrupt, corruptFailure.Message, StringComparison.Ordinal);
        Assert.Contains("Not a valid EPUB archive", corruptFailure.Message, StringComparison.Ordinal);

        string notEpub = EpubBuilder.Book().WithoutContainer().Build(caseDirectory, "no-container.epub");
        ImportFailedException containerFailure = Assert.Throws<ImportFailedException>(
            () => BookWorkflowFixture.Open(CreateDataRoot(caseDirectory)).Import(notEpub));
        Assert.Contains(notEpub, containerFailure.Message, StringComparison.Ordinal);
        Assert.Contains("container.xml", containerFailure.Message, StringComparison.Ordinal);

        string noSpine = EpubBuilder.Book().AddChapter("Text/ch.xhtml", "Body").WithoutSpine().Build(caseDirectory, "no-spine.epub");
        ImportFailedException spineFailure = Assert.Throws<ImportFailedException>(
            () => BookWorkflowFixture.Open(CreateDataRoot(caseDirectory)).Import(noSpine));
        Assert.Contains(noSpine, spineFailure.Message, StringComparison.Ordinal);
        Assert.Contains("spine is missing", spineFailure.Message, StringComparison.Ordinal);

        string zeroXhtml = EpubBuilder.Book()
            .AddResource("Styles/style.css", "text/css")
            .Build(caseDirectory, "no-xhtml.epub");
        ImportFailedException zeroFailure = Assert.Throws<ImportFailedException>(
            () => BookWorkflowFixture.Open(CreateDataRoot(caseDirectory)).Import(zeroXhtml));
        Assert.Contains(zeroXhtml, zeroFailure.Message, StringComparison.Ordinal);
        Assert.Contains("no usable XHTML", zeroFailure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_epub_file_fails_with_named_path()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("missing-epub");
        string missing = Path.Combine(caseDirectory, "absent.epub");

        ImportFailedException failure = Assert.Throws<ImportFailedException>(
            () => BookWorkflowFixture.Open(CreateDataRoot(caseDirectory)).Import(missing));
        Assert.Contains(missing, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_succeeds_when_data_root_uses_forward_slashes()
    {
        // A data root configured with forward slashes (valid on Windows) must not make the
        // archive's own extraction area misclassify as an unsafe archive path.
        string caseDirectory = WorkPaths.NewCaseDirectory("forward-slash-root");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/only.xhtml", "Only chapter body")
            .Build(caseDirectory, "forward.epub");

        var workflow = BookWorkflowFixture.Open(dataRoot.Replace('\\', '/'));
        ImportResult result = workflow.Import(epub);

        Chapter chapter = Assert.Single(result.Chapters);
        Assert.Equal("Text/only.xhtml", chapter.SourceHref);
        Assert.Contains("Only chapter body", chapter.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Escaped_fragment_and_unicode_manifest_hrefs_resolve_to_their_documents()
    {
        // Real-world EPUBs percent-encode manifest hrefs while the archive entries carry the raw
        // names: '%20' for spaces, unicode escaped as UTF-8, fragments stripped, not looked up.
        string caseDirectory = WorkPaths.NewCaseDirectory("escaped-hrefs");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/my chapter.xhtml", "Space name body", manifestHref: "Text/my%20chapter.xhtml")
            .AddChapter("Text/encodéd.xhtml", "Unicode name body", manifestHref: "Text/encod%C3%A9d.xhtml")
            .AddChapter("Text/third.xhtml", "Fragment href body", manifestHref: "Text/third.xhtml#section-2")
            .SetSpineOrder("Text/my%20chapter.xhtml", "Text/encod%C3%A9d.xhtml", "Text/third.xhtml#section-2")
            .Build(caseDirectory, "escaped.epub");

        ImportResult result = BookWorkflowFixture.Open(dataRoot).Import(epub);

        Assert.Equal(
            ["Text/my%20chapter.xhtml", "Text/encod%C3%A9d.xhtml", "Text/third.xhtml#section-2"],
            result.Chapters.Select(chapter => chapter.SourceHref).ToArray());
        Assert.Contains("Space name body", result.Chapters[0].Text, StringComparison.Ordinal);
        Assert.Contains("Unicode name body", result.Chapters[1].Text, StringComparison.Ordinal);
        Assert.Contains("Fragment href body", result.Chapters[2].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..%2F..%2Fescape.xhtml")]
    [InlineData("Text%2F..%2F..%2Fescape.xhtml")]
    [InlineData("%2e%2e/escape.xhtml")]
    [InlineData("Text/..%5C..%5Cescape.xhtml")]
    [InlineData("C:%5Cevil.xhtml")]
    [InlineData("Text%2Fx%3Aevil.xhtml")]
    [InlineData("http://evil.example/book.xhtml")]
    [InlineData("%2F%2Fevil.example%2Fbook.xhtml")]
    [InlineData("Text/ch%00.xhtml")]
    public void Encoded_hostile_manifest_hrefs_are_rejected_after_decoding(string manifestHref)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("evil-hrefs");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ok.xhtml", "Ok body")
            .AddManifestReference(manifestHref)
            .SetSpineOrder("Text/ok.xhtml", manifestHref)
            .Build(caseDirectory, $"evil-{Guid.NewGuid():N}.epub");

        ImportFailedException failure = Assert.Throws<ImportFailedException>(
            () => BookWorkflowFixture.Open(dataRoot).Import(epub));

        Assert.Contains(manifestHref, failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dataRoot, "escape.xhtml")));
        Assert.False(File.Exists(Path.Combine(caseDirectory, "evil.example", "book.xhtml")));
    }
}
