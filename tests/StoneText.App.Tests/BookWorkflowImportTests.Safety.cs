using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>Import ownership and visible failures at the Calibre conversion boundary.</summary>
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
        string caseDirectory = WorkPaths.NewCaseDirectory("forward-slash-root");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/only.xhtml", "Only chapter body")
            .Build(caseDirectory, "forward.epub");

        var workflow = BookWorkflowFixture.Open(dataRoot.Replace('\\', '/'));
        ImportResult result = workflow.Import(epub);
        Chapter chapter = Assert.Single(result.Chapters);
        Assert.Equal("Ignored Heading", chapter.Title);
        Assert.Equal("Ignored Heading\n\nOnly chapter body", chapter.Text);
        Assert.Equal(Path.Combine(result.Tree.CalibreDirectory, "book.txt"), result.Tree.CalibreText);
    }
}
