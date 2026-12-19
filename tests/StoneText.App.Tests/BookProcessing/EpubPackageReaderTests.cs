using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.BookProcessing;

public sealed class EpubPackageReaderTests
{
    [Fact]
    public void Read_returns_opf_metadata_and_cover_image()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-metadata");
        string epubPath = EpubBuilder.Book()
            .WithMetadata("Metadata Title", "urn:uuid:meta-1", author: "Metadata Author", language: "de", publisher: "Metadata Publisher")
            .AddCover("Images/cover.png", "image/png", "fake-png-bytes")
            .AddChapterParagraphs("Text/ch01.xhtml", "Chapter 1", ["First body."])
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        Assert.Equal("Metadata Title", package.Title);
        Assert.Equal("Metadata Author", package.Author);
        Assert.Equal("de", package.Language);
        Assert.Equal("Metadata Publisher", package.Publisher);
        Assert.NotNull(package.Cover);
        Assert.Equal("image/png", package.Cover!.MediaType);
        Assert.Equal("OEBPS/Images/cover.png", package.Cover.Href);
        Assert.Equal(Encoding.UTF8.GetBytes("fake-png-bytes"), package.Cover.Bytes);
    }

    [Fact]
    public void Read_finds_the_cover_through_the_legacy_meta_reference()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-legacy-cover");
        string epubPath = EpubBuilder.Book()
            .AddCover("Images/cover.jpg", "image/jpeg", "fake-jpeg-bytes", legacyMeta: true)
            .AddChapterParagraphs("Text/ch01.xhtml", "Chapter 1", ["First body."])
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        Assert.NotNull(package.Cover);
        Assert.Equal("image/jpeg", package.Cover!.MediaType);
        Assert.Equal(Encoding.UTF8.GetBytes("fake-jpeg-bytes"), package.Cover.Bytes);
    }

    [Fact]
    public void Read_prefers_epub3_navigation_and_reads_landmarks()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-nav");
        string epubPath = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "Chapter 1", ["First body."])
            .AddChapterParagraphs("Text/ch02.xhtml", "Chapter 2", ["Second body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .SetTocOrder("Text/ch02.xhtml", "Text/ch01.xhtml")
            .AddNavEntry("Text/ch01.xhtml", "Nav One")
            .AddNavEntry("Text/ch02.xhtml", "Nav Two")
            .AddLandmark("bodymatter", "Text/ch01.xhtml", "Start")
            .AddLandmark("toc", "Text/ch02.xhtml", "Contents")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        Assert.Equal(["Nav One", "Nav Two"], package.TocEntries.Select(entry => entry.Title).ToArray());
        Assert.Equal("OEBPS/Text/ch01.xhtml", package.TocEntries[0].Href);
        Assert.Collection(package.Landmarks,
            landmark =>
            {
                Assert.Equal("bodymatter", landmark.Type);
                Assert.Equal("OEBPS/Text/ch01.xhtml", landmark.Href);
            },
            landmark =>
            {
                Assert.Equal("toc", landmark.Type);
                Assert.Equal("OEBPS/Text/ch02.xhtml", landmark.Href);
            });
        Assert.Equal(["bodymatter"], package.Chapters[0].LandmarkTypes);
        Assert.Equal(["toc"], package.Chapters[1].LandmarkTypes);
    }

    [Fact]
    public void Read_falls_back_to_ncx_titles_and_skips_deleted_documents()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-ncx-stale");
        string epubPath = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "Alpha", ["First body."])
            .AddChapterParagraphs("Text/ch02.xhtml", "Beta", ["Second body."])
            .AddChapterParagraphs("Text/ch03.xhtml", "Gamma", ["Third body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .Build(root, "book.epub");
        SetTocTitles(epubPath, ["Alpha", "Beta", "Gamma"]);

        using (ZipArchive archive = ZipFile.Open(epubPath, ZipArchiveMode.Update))
            archive.GetEntry("OEBPS/Text/ch02.xhtml")!.Delete();

        EpubPackage package = EpubPackageReader.Read(epubPath);

        Assert.Equal(["Alpha", "Gamma"], package.TocEntries.Select(entry => entry.Title).ToArray());
    }

    [Fact]
    public void Read_uses_ncx_titles_when_the_navigation_document_has_only_landmarks()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-landmarks-only");
        string epubPath = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "Chapter 1", ["First body."])
            .AddChapterParagraphs("Text/ch02.xhtml", "Chapter 2", ["Second body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .AddLandmark("bodymatter", "Text/ch01.xhtml", "Start")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        Assert.Equal(["TOC entry 1", "TOC entry 2"], package.TocEntries.Select(entry => entry.Title).ToArray());
        Assert.Equal(["bodymatter"], package.Landmarks.Select(landmark => landmark.Type).ToArray());
    }

    [Fact]
    public void Read_reports_spine_linear_flags()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-linear");
        string epubPath = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "Chapter 1", ["First body."])
            .AddChapterParagraphs("Text/ch02.xhtml", "Chapter 2", ["Second body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .WithNonLinear("Text/ch02.xhtml")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        Assert.Collection(package.Spine,
            item => Assert.True(item.Linear),
            item => Assert.False(item.Linear));
        Assert.True(package.Chapters[0].Linear);
        Assert.False(package.Chapters[1].Linear);
    }

    [Fact]
    public void Read_extracts_emphasis_scene_breaks_and_skips_footnotes()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-emphasis");
        string epubPath = EpubBuilder.Book()
            .AddRawDocument("Text/ch01.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>Ignored</title></head><body><h1>Chapter 1</h1><p>Before <em>silent thought.</em> After.<sup>1</sup><aside epub:type="footnote"><p>Footnote words.</p></aside></p><hr/><p>Final <i>quiet words</i> here.</p></body></html>
                """)
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        EpubExtractedChapter chapter = Assert.Single(package.Chapters);
        Assert.Equal("Chapter 1", chapter.Title);
        Assert.Equal(
            "Chapter 1\n\nBefore *silent thought.* After.\n\n***\n\nFinal *quiet words* here.",
            chapter.Text);
    }

    [Fact]
    public void Read_preserves_emphasis_and_line_breaks_inside_pre()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-pre");
        string epubPath = EpubBuilder.Book()
            .AddRawDocument("Text/ch01.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Ignored</title></head><body><h1>Chapter 1</h1><pre>first <em>quiet</em> line<br/>second <i>soft</i> line</pre></body></html>
                """)
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        EpubExtractedChapter chapter = Assert.Single(package.Chapters);
        Assert.Equal("Chapter 1\n\nfirst *quiet* line\nsecond *soft* line", chapter.Text);
    }

    [Fact]
    public void Read_moves_emphasis_whitespace_outside_the_stars()
    {
        string text = ExtractText("epub-package-emphasis-whitespace",
            "<p>He saw <em> text </em> here.</p><p><em>I've unlocked a skill! </em>rejoiced Han.</p>");

        Assert.Equal("Chapter 1\n\nHe saw *text* here.\n\n*I've unlocked a skill!* rejoiced Han.", text);
    }

    [Fact]
    public void Read_does_not_double_or_wrap_whitespace_only_emphasis()
    {
        string text = ExtractText("epub-package-emphasis-nested",
            "<p><em>outer <i>inner</i></em></p><p>foo<em> </em>bar and <em>word</em>!</p>");

        Assert.Equal("Chapter 1\n\n*outer inner*\n\nfoo bar and *word*!", text);
    }

    [Fact]
    public void Read_moves_emphasis_whitespace_outside_the_stars_inside_pre()
    {
        string text = ExtractText("epub-package-pre-emphasis-whitespace",
            "<pre>first <em> quiet </em> line</pre><pre>a <em>outer <i>inner</i> </em> b</pre>");

        Assert.Equal("Chapter 1\n\nfirst *quiet* line\n\na *outer inner* b", text);
    }

    [Fact]
    public void Read_strips_invisible_format_private_use_and_control_characters()
    {
        string text = ExtractText("epub-package-invisible",
            "<p>***&#x200B;</p><p>Is&#x2019;Bheuv&#x014D;&#x200C;Kvel foo&#x100000;bar a&#xFEFF;b c&#x2060;d e&#x7F;f</p><p>Real words follow here.</p>");

        Assert.Equal(
            "Chapter 1\n\n***\n\nIs\u2019Bheuv\u014DKvel foobar ab cd ef\n\nReal words follow here.",
            text);
    }

    [Fact]
    public void Read_skips_raw_url_anchor_text_but_keeps_prose_anchor_text()
    {
        string text = ExtractText("epub-package-raw-url-anchor",
            "<p>Kiymetl<a href=\"https://i.ibb.co/HP35QZv/Kiymetl.png\">https://i.ibb.co/HP35QZv/Kiymetl.png</a> next</p>"
            + "<p>Kiymetl<a href=\"https://example.com/plate.png\">https://example.com/plate.png</a>next</p>"
            + "<p>See <a href=\"https://example.com\">https://example.com</a>.</p>"
            + "<p>See <a href=\"https://example.com\">the guild charter</a>.</p>"
            + "<p>Visit <a href=\"https://example.com\">www.example.com</a> or <a href=\"mailto:author@example.com\">mailto:author@example.com</a> today</p>"
            + "<pre>Kiymetl<a href=\"https://example.com/plate.png\">https://example.com/plate.png</a>next</pre>");

        Assert.Equal(
            "Chapter 1\n\nKiymetl next\n\nKiymetl next\n\nSee.\n\nSee the guild charter.\n\nVisit or today\n\nKiymetl next",
            text);
    }

    [Fact]
    public void Read_does_not_insert_space_before_punctuation_after_skipped_url_anchor_in_pre()
    {
        string text = ExtractText("epub-package-pre-url-anchor-punctuation",
            "<pre>Kiymetl<a href=\"https://example.com/x.png\">https://example.com/x.png</a>.</pre>");

        Assert.Equal("Chapter 1\n\nKiymetl.", text);
    }

    [Fact]
    public void Read_skips_an_illustration_only_chapter()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-illustration");
        string epubPath = EpubBuilder.Book()
            .AddRawDocument("Text/ch01.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Plates</title></head><body><h1>Plates</h1><p><img src="plate.png" alt="A plate"/></p></body></html>
                """)
            .AddChapterParagraphs("Text/ch02.xhtml", "Chapter 2", ["Real body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        EpubExtractedChapter chapter = Assert.Single(package.Chapters);
        Assert.Equal("Chapter 2", chapter.Title);
        Assert.Equal("Chapter 2\n\nReal body.", chapter.Text);
    }

    [Fact]
    public void Read_returns_an_empty_package_for_a_non_epub_file()
    {
        string root = WorkPaths.NewCaseDirectory("epub-package-not-epub");
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "book.epub");
        File.WriteAllText(path, "not a zip archive", new UTF8Encoding(false));

        EpubPackage package = EpubPackageReader.Read(path);

        Assert.Null(package.Title);
        Assert.Empty(package.Chapters);
        Assert.Empty(package.TocEntries);
    }

    private static string ExtractText(string caseName, string body)
    {
        string root = WorkPaths.NewCaseDirectory(caseName);
        string epubPath = EpubBuilder.Book()
            .AddRawDocument("Text/ch01.xhtml",
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
                + "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Ignored</title></head><body><h1>Chapter 1</h1>"
                + body
                + "</body></html>")
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(root, "book.epub");

        EpubPackage package = EpubPackageReader.Read(epubPath);

        return Assert.Single(package.Chapters).Text;
    }

    private static void SetTocTitles(string epubPath, IReadOnlyList<string> titles)
    {
        using ZipArchive archive = ZipFile.Open(epubPath, ZipArchiveMode.Update);
        ZipArchiveEntry entry = archive.GetEntry("OEBPS/toc.ncx")!;
        XDocument document;
        using (Stream stream = entry.Open())
            document = XDocument.Load(stream);
        XNamespace ns = "http://www.daisy.org/z3986/2005/ncx/";
        XElement[] points = document.Descendants(ns + "navPoint").ToArray();
        for (int index = 0; index < points.Length; index++)
            points[index].Element(ns + "navLabel")!.Element(ns + "text")!.Value = titles[index];
        entry.Delete();
        using var writer = new StreamWriter(archive.CreateEntry("OEBPS/toc.ncx").Open(), new UTF8Encoding(false));
        writer.Write(document.ToString());
    }
}
