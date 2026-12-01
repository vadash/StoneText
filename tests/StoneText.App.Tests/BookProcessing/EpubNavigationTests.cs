using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.BookProcessing;

public sealed class EpubNavigationTests
{
    [Fact]
    public void ReadChapterTitles_skips_entries_whose_files_were_deleted()
    {
        string root = WorkPaths.NewCaseDirectory("epub-navigation-stale");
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

        Assert.Equal(["Alpha", "Gamma"], EpubNavigation.ReadChapterTitles(epubPath));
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
