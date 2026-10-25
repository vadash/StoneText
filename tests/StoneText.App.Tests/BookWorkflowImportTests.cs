using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Behavioral tests for the application-facing BookWorkflow seam: import, chapter inclusion, safe
/// naming, and visible failures, asserted through user-visible outcomes on real files.
/// </summary>
public sealed class BookWorkflowImportTests
{
    [Fact]
    public void Import_reads_chapters_in_exact_spine_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("spine-order");
        string dataRoot = CreateDataRoot(caseDirectory);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/aaa_first_filename.xhtml", "Doc alpha body")
            .AddChapter("Text/bbb_second_filename.xhtml", "Doc beta body")
            .AddChapter("Text/ccc_third_filename.xhtml", "Doc gamma body")
            .AddChapter("Text/ddd_fourth_filename.xhtml", "Doc delta body")
            .SetSpineOrder(
                "Text/ddd_fourth_filename.xhtml",
                "Text/ccc_third_filename.xhtml",
                "Text/bbb_second_filename.xhtml",
                "Text/aaa_first_filename.xhtml")
            .SetTocOrder(
                "Text/bbb_second_filename.xhtml",
                "Text/ddd_fourth_filename.xhtml",
                "Text/aaa_first_filename.xhtml",
                "Text/ccc_third_filename.xhtml")
            .Build(caseDirectory, "book.epub");

        var workflow = new BookWorkflow(dataRoot);
        ImportResult result = workflow.Import(epub);

        Assert.Equal(
            [
                "Text/ddd_fourth_filename.xhtml",
                "Text/ccc_third_filename.xhtml",
                "Text/bbb_second_filename.xhtml",
                "Text/aaa_first_filename.xhtml",
            ],
            result.Chapters.Select(chapter => chapter.SourceHref).ToArray());
        Assert.Equal([1, 2, 3, 4], result.Chapters.Select(chapter => chapter.SpinePosition).ToArray());
        Assert.Contains("Doc alpha body", result.Chapters[3].Text, StringComparison.Ordinal);
        Assert.Contains("Doc delta body", result.Chapters[0].Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Extraction decision (spec §4 "speech text … excluding EPUB markup", no silent removal):
    /// chapter text is the spine document's body content. Head/title and script/style subtrees
    /// are document metadata or code, not speech, and are excluded; body content — headings and
    /// inline footnotes included — is kept, and text nodes concatenate exactly as they appear:
    /// no invented separators or whitespace, so adjacent blocks fuse only where the source does.
    /// </summary>
    [Fact]
    public void Included_chapter_text_preserves_exact_body_text_in_order()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("exact-text");
        string dataRoot = CreateDataRoot(caseDirectory);
        string rawDocument =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Front title text</title><style>p { color: red }</style><script>headCode();</script></head><body>
            <p>Line one.  Double space.</p><p>&amp; entity &lt;kept&gt;<sup><a href="#note-1">1</a></sup></p>
            <div><p>Nested text</p>trailing text node<script>bodyCode();</script><style>div { }</style></div><!-- a comment that must not appear -->
            </body></html>
            """;
        string epub = EpubBuilder.Book()
            .AddRawDocument("Text/front.xhtml", rawDocument)
            .AddChapter("Text/second.xhtml", "Second chapter body")
            .SetSpineOrder("Text/front.xhtml", "Text/second.xhtml")
            .Build(caseDirectory, "exact.epub");

        var workflow = new BookWorkflow(dataRoot);
        workflow.Import(epub);

        Chapter[] included = workflow.GetIncludedChapters().ToArray();
        Assert.Equal(2, included.Length);
        // Body text nodes are concatenated exactly as they appear: the inter-element newlines
        // stay, no separator is invented between adjacent blocks, the entity keeps its decoded
        // text, and the inline footnote marker fuses with the paragraph. No normalization.
        Assert.StartsWith("\nLine one.", included[0].Text, StringComparison.Ordinal);
        Assert.Contains("Double space.& entity <kept>1\n", included[0].Text, StringComparison.Ordinal);
        Assert.Contains("Nested texttrailing text node\n", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Front title text", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("color: red", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("headCode", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("bodyCode", included[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("a comment that must not appear", included[0].Text, StringComparison.Ordinal);
        // Body headings are body content and stay, joined to the body with no invented separator.
        Assert.Contains("Ignored HeadingSecond chapter body", included[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_chapter_body_stays_an_included_chapter_with_empty_text()
    {
        // An empty body is a real spine document, not a reason to renumber or drop rows: the
        // chapter keeps its position, stays included, and carries the exact empty body text.
        string caseDirectory = WorkPaths.NewCaseDirectory("empty-chapter");
        string dataRoot = CreateDataRoot(caseDirectory);
        string emptyDocument =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Empty</title></head><body></body></html>
            """;
        string epub = EpubBuilder.Book()
            .AddChapter("Text/normal.xhtml", "Normal body")
            .AddRawDocument("Text/empty.xhtml", emptyDocument)
            .SetSpineOrder("Text/normal.xhtml", "Text/empty.xhtml")
            .Build(caseDirectory, "empty-chapter.epub");

        var workflow = new BookWorkflow(dataRoot);
        ImportResult result = workflow.Import(epub);

        Assert.Equal(["Text/normal.xhtml", "Text/empty.xhtml"], result.Chapters.Select(chapter => chapter.SourceHref).ToArray());
        Chapter empty = result.Chapters[1];
        Assert.Equal(2, empty.SpinePosition);
        Assert.Equal(string.Empty, empty.Text);
        Assert.True(empty.Included);
        Assert.Equal(["Text/normal.xhtml", "Text/empty.xhtml"], workflow.GetIncludedChapters().Select(chapter => chapter.SourceHref).ToArray());
    }

    [Fact]
    public async Task Edge_view_beyond_ten_rows_shows_first_and_last_five()
    {
        (BookWorkflow workflow, MainWindowViewModel model, ImportResult _) = await ImportAsync(12, "edge-twelve");

        Assert.Equal(10, model.Rows.Count);
        Assert.Equal(
            [1, 2, 3, 4, 5, 8, 9, 10, 11, 12],
            model.Rows.Select(row => row.Chapter.SpinePosition).ToArray());
        Assert.Equal(12, workflow.CurrentImport!.Chapters.Count);
    }

    [Fact]
    public async Task Edge_view_up_to_ten_rows_shows_every_row_once()
    {
        (_, MainWindowViewModel tenRows, _) = await ImportAsync(10, "edge-ten");
        Assert.Equal(10, tenRows.Rows.Count);
        Assert.Equal(10, tenRows.Rows.Select(row => row.Chapter.SpinePosition).Distinct().Count());

        (_, MainWindowViewModel oneRow, _) = await ImportAsync(1, "edge-one");
        Assert.Single(oneRow.Rows);

        (_, MainWindowViewModel elevenRows, _) = await ImportAsync(11, "edge-eleven");
        Assert.Equal(10, elevenRows.Rows.Count);
        Assert.Equal([1, 2, 3, 4, 5, 7, 8, 9, 10, 11], elevenRows.Rows.Select(row => row.Chapter.SpinePosition).ToArray());
    }

    [Fact]
    public async Task Checkbox_toggles_drive_included_chapter_text()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) = await ImportAsync(12, "toggle");

        model.Rows[1].Included = false;
        Chapter[] included = workflow.GetIncludedChapters().ToArray();
        Assert.Equal(11, included.Length);
        Assert.DoesNotContain(included, chapter => chapter.SourceHref == "Text/ch11.xhtml");
        Assert.Equal(
            ["Text/ch12.xhtml", "Text/ch10.xhtml", "Text/ch09.xhtml"],
            included.Take(3).Select(chapter => chapter.SourceHref).ToArray());

        Assert.DoesNotContain("Chapter 11 body", string.Concat(included.Select(chapter => chapter.Text)), StringComparison.Ordinal);

        model.Rows[1].Included = true;
        Assert.Equal(12, workflow.GetIncludedChapters().Count);
    }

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

        new BookWorkflow(dataRoot).Import(epub);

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
        ImportResult longResult = new BookWorkflow(dataRoot).Import(longEpub);
        Assert.Equal(80, longResult.BookStem.EnumerateRunes().Count());
        Assert.Equal(Repeat("\U0001F600", 80), longResult.BookStem);

        string spacedEpub = Path.Combine(caseDirectory, "my book . . .epub");
        File.Copy(longEpub, spacedEpub);
        ImportResult spacedResult = new BookWorkflow(dataRoot).Import(spacedEpub);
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
            var workflow = new BookWorkflow(dataRootForCase);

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

        ImportFailedException failure = Assert.Throws<ImportFailedException>(() => new BookWorkflow(dataRoot).Import(epub));
        Assert.Contains("Text/evil.xhtml", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupt_non_epub_missing_spine_and_zero_xhtml_fail_visibly()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("bad-archives");
        string corrupt = Path.Combine(caseDirectory, "corrupt.epub");
        File.WriteAllBytes(corrupt, "this is not a zip archive"u8.ToArray());

        ImportFailedException corruptFailure = Assert.Throws<ImportFailedException>(
            () => new BookWorkflow(CreateDataRoot(caseDirectory)).Import(corrupt));
        Assert.Contains(corrupt, corruptFailure.Message, StringComparison.Ordinal);
        Assert.Contains("Not a valid EPUB archive", corruptFailure.Message, StringComparison.Ordinal);

        string notEpub = EpubBuilder.Book().WithoutContainer().Build(caseDirectory, "no-container.epub");
        ImportFailedException containerFailure = Assert.Throws<ImportFailedException>(
            () => new BookWorkflow(CreateDataRoot(caseDirectory)).Import(notEpub));
        Assert.Contains(notEpub, containerFailure.Message, StringComparison.Ordinal);
        Assert.Contains("container.xml", containerFailure.Message, StringComparison.Ordinal);

        string noSpine = EpubBuilder.Book().AddChapter("Text/ch.xhtml", "Body").WithoutSpine().Build(caseDirectory, "no-spine.epub");
        ImportFailedException spineFailure = Assert.Throws<ImportFailedException>(
            () => new BookWorkflow(CreateDataRoot(caseDirectory)).Import(noSpine));
        Assert.Contains(noSpine, spineFailure.Message, StringComparison.Ordinal);
        Assert.Contains("spine is missing", spineFailure.Message, StringComparison.Ordinal);

        string zeroXhtml = EpubBuilder.Book()
            .AddResource("Styles/style.css", "text/css")
            .Build(caseDirectory, "no-xhtml.epub");
        ImportFailedException zeroFailure = Assert.Throws<ImportFailedException>(
            () => new BookWorkflow(CreateDataRoot(caseDirectory)).Import(zeroXhtml));
        Assert.Contains(zeroXhtml, zeroFailure.Message, StringComparison.Ordinal);
        Assert.Contains("no usable XHTML", zeroFailure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_epub_file_fails_with_named_path()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("missing-epub");
        string missing = Path.Combine(caseDirectory, "absent.epub");

        ImportFailedException failure = Assert.Throws<ImportFailedException>(
            () => new BookWorkflow(CreateDataRoot(caseDirectory)).Import(missing));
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

        var workflow = new BookWorkflow(dataRoot.Replace('\\', '/'));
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

        ImportResult result = new BookWorkflow(dataRoot).Import(epub);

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
            () => new BookWorkflow(dataRoot).Import(epub));

        Assert.Contains(manifestHref, failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(dataRoot, "escape.xhtml")));
        Assert.False(File.Exists(Path.Combine(caseDirectory, "evil.example", "book.xhtml")));
    }

    [Fact]
    [Trait("Tier", "Slow")]
    public async Task Killing_a_real_import_process_leaves_no_resume_records_and_reopen_starts_fresh()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("interrupt");
        string dataRoot = CreateDataRoot(caseDirectory);
        // One large chapter keeps each import's extraction+parse long enough that the
        // termination reliably lands while owned extraction is under way.
        string largeBody = string.Concat(Enumerable.Repeat("Interruption fixture sentence. ", 120_000));
        string epub = EpubBuilder.Book()
            .AddChapter("Text/big.xhtml", largeBody)
            .Build(caseDirectory, "big.epub");
        string unrelated = Path.Combine(dataRoot, "unrelated.txt");
        File.WriteAllText(unrelated, "user data");
        byte[] epubHash = Sha256(epub);

        (string hostPath, string childDllPath) = WorkflowChildFixture.EnsureBuilt();
        using var desktop = DesktopSession.Create();
        using var child = desktop.Launch(
            hostPath,
            arguments: $"exec \"{childDllPath}\" import \"{dataRoot}\" \"{epub}\" 24",
            workingDirectory: caseDirectory);

        // Wait until the child's owned extraction has started (a conversion work tree with the
        // extracted archive area on disk), then terminate the process mid-flight.
        string workRoot = Path.Combine(dataRoot, "work");
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            bool extractionStarted = Directory.Exists(workRoot) && Directory
                .GetDirectories(workRoot)
                .Any(tree => Directory.Exists(Path.Combine(tree, "analysis", "epub")));
            if (extractionStarted)
                break;
            if (child.Process.HasExited)
            {
                string stderr = await child.DrainStdErrAsync(TimeSpan.FromSeconds(2));
                Assert.Fail($"Import child exited before termination with code {child.Process.ExitCode}: {stderr}");
            }

            Thread.Sleep(50);
        }

        child.Process.Kill(entireProcessTree: true);
        child.Process.WaitForExit(30_000);
        Assert.True(child.Process.HasExited);

        // Reopening is a fresh workflow instance, exactly like relaunching the app: a fresh
        // conversion identity, no resume offer, no resumable record anywhere under the DATA root.
        ImportResult fresh = new BookWorkflow(dataRoot).Import(epub);

        string[] preExistingTrees = Directory.GetDirectories(workRoot)
            .Select(directory => Path.GetFileName(directory)!)
            .Where(id => id != fresh.ConversionId)
            .ToArray();
        Assert.NotEmpty(preExistingTrees);
        Assert.DoesNotContain(fresh.ConversionId, preExistingTrees);
        string[] entries = Directory.EnumerateFileSystemEntries(dataRoot, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetFileName(entry)!)
            .ToArray();
        Assert.DoesNotContain("snapshot.json", entries);
        Assert.DoesNotContain("recovery.json", entries);
        // Interrupted owned work is never deleted by a reopen, and nothing nonowned was touched.
        foreach (string id in preExistingTrees)
            Assert.True(Directory.Exists(Path.Combine(workRoot, id)), $"Owned work tree {id} vanished.");
        Assert.Equal("user data", File.ReadAllText(unrelated));
        Assert.Equal(epubHash, Sha256(epub));
        Assert.Equal(
            ["analysis", "native", "preview", "tmp"],
            Directory.GetDirectories(Path.Combine(workRoot, fresh.ConversionId))
                .Select(directory => Path.GetFileName(directory)!)
                .Order()
                .ToArray());
    }

    private static async Task<(BookWorkflow Workflow, MainWindowViewModel Model, ImportResult Result)> ImportAsync(
        int chapterCount, string label)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(label);
        string dataRoot = CreateDataRoot(caseDirectory);
        var builder = EpubBuilder.Book();
        for (int index = 1; index <= chapterCount; index++)
            builder.AddChapter($"Text/ch{index:00}.xhtml", $"Chapter {index} body");
        string epub = builder.Build(caseDirectory, "book.epub");

        var workflow = new BookWorkflow(dataRoot);
        var model = new MainWindowViewModel(workflow, action => action()) { PickEpubPath = () => epub };
        await model.ImportAsync();
        return (workflow, model, workflow.CurrentImport!);
    }

    private static string CreateDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string Repeat(string text, int count)
    {
        var builder = new System.Text.StringBuilder(text.Length * count);
        for (int index = 0; index < count; index++)
            builder.Append(text);
        return builder.ToString();
    }

    private static byte[] Sha256(string path) =>
        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
}
