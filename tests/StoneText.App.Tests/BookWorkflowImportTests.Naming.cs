using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Ownership of the imported copy: a fresh identity per import, no resume records after a
/// completed one, no overwrite on collision, and a naming plan that creates no export.
/// </summary>
public sealed partial class BookWorkflowImportTests
{
    [Fact]
    public void Import_allocates_fresh_uuid_and_owned_work_tree()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("work-tree");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/only.xhtml", "Only body").Build(caseDirectory, "book.epub");

        var workflow = new BookWorkflow(dataRoot);
        ImportResult first = workflow.Import(epub);
        ImportResult second = workflow.Import(epub);

        Assert.NotEqual(first.ConversionId, second.ConversionId);
        foreach (ImportResult result in new[] { first, second })
        {
            Assert.Equal(Path.Combine(dataRoot, "work", result.ConversionId), result.WorkRoot);
            Assert.Equal(
                ["analysis", "native", "preview", "tmp"],
                Directory.GetDirectories(result.WorkRoot).Select(directory => Path.GetFileName(directory)!).Order().ToArray());
            Assert.Empty(Directory.GetFiles(result.WorkRoot));
            Assert.Equal(Path.Combine(result.WorkRoot, "tmp"), result.ConversionTempPath);
            Assert.Equal(result.ConversionTempPath, result.ChildEnvironment["TEMP"]);
            Assert.Equal(result.ConversionTempPath, result.ChildEnvironment["TMP"]);
        }
    }

    [Fact]
    public void Reopen_after_completed_import_allocates_fresh_id_with_no_resume_records()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("no-resume");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/ch.xhtml", "Body").Build(caseDirectory, "book.epub");

        new BookWorkflow(dataRoot).Import(epub);
        // A reopen is a new workflow instance; import restarts with a fresh identity and nothing
        // that could be classified as resumable progress exists anywhere under the DATA root.
        var reopened = new BookWorkflow(dataRoot);
        reopened.Import(epub);

        Assert.False(reopened.CurrentImport is null);
        string[] entries = Directory.EnumerateFileSystemEntries(dataRoot, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetFileName(entry)!)
            .ToArray();
        Assert.DoesNotContain("snapshot.json", entries);
        Assert.DoesNotContain("recovery.json", entries);
    }

    [Fact]
    public void Work_folder_collision_fails_without_overwrite()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("collision");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/ch.xhtml", "Body").Build(caseDirectory, "book.epub");
        const string fixedId = "00000000-0000-0000-0000-000000000000";
        string planted = Path.Combine(dataRoot, "work", fixedId, "native");
        Directory.CreateDirectory(planted);
        File.WriteAllText(Path.Combine(planted, "sentinel.txt"), "keep");

        var workflow = new BookWorkflow(dataRoot, () => fixedId);
        ImportFailedException failure = Assert.Throws<ImportFailedException>(() => workflow.Import(epub));

        Assert.Contains(fixedId, failure.Message, StringComparison.Ordinal);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(planted, "sentinel.txt")));
        Assert.Null(workflow.CurrentImport);
    }

    [Fact]
    public void Naming_plan_uses_stem_and_uuid_and_creates_no_export()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("naming");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book().AddChapter("Text/ch.xhtml", "Body").Build(caseDirectory, "my book.epub");

        ImportResult result = new BookWorkflow(dataRoot).Import(epub);

        Assert.Equal("my book", result.BookStem);
        Assert.Equal("my book--" + result.ConversionId, result.Naming.FolderName);
        Assert.Equal("my book--" + result.ConversionId + ".json", result.Naming.MetadataFileName);
        Assert.False(Directory.Exists(Path.Combine(dataRoot, "books")));
    }
}
