using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using StoneText.App.BookProcessing;

namespace StoneText.App.Tests.Fixtures;

/// <summary>Scripted Calibre imports fed by the production EPUB reader, with local extraction
/// only for non-standard test EPUBs the production reader cannot extract.</summary>
internal static class TestEpubCalibre
{
    public static ScriptedCalibreBook Read(string epubPath)
    {
        EpubPackage epubPackage = EpubPackageReader.Read(epubPath);
        if (epubPackage.Chapters.Count > 0)
            return Book(Extracted(epubPackage), epubPackage);
        using ZipArchive archive = ZipFile.OpenRead(epubPath);
        XDocument package = ReadPackage(archive);
        var manifest = package.Descendants()
            .Where(element => element.Name.LocalName == "item")
            .ToDictionary(element => element.Attribute("id")!.Value, element => element.Attribute("href")!.Value);
        string packagePath = archive.Entries
            .Single(entry => entry.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase)).FullName;
        string packageDirectory = Path.GetDirectoryName(packagePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        var chapters = new List<CalibreChapter>();
        foreach (string id in package.Descendants()
                     .Where(element => element.Name.LocalName == "itemref")
                     .Select(element => element.Attribute("idref")!.Value))
        {
            string href = Uri.UnescapeDataString(manifest[id].Split('#')[0]).Replace('\\', '/');
            string entryPath = Path.Combine(packageDirectory, href.Replace('/', Path.DirectorySeparatorChar))
                .Replace(Path.DirectorySeparatorChar, '/');
            chapters.Add(ReadChapter(archive.GetEntry(entryPath)
                ?? throw new InvalidOperationException($"Test EPUB spine document '{href}' is missing."), chapters.Count));
        }
        return Book(chapters, epubPackage);
    }

    public static ScriptedCalibreBook ReadAll(string epubPath)
    {
        EpubPackage epubPackage = EpubPackageReader.Read(epubPath);
        if (epubPackage.Chapters.Count > 0)
            return Book(Extracted(epubPackage));
        using ZipArchive archive = ZipFile.OpenRead(epubPath);
        var chapters = new List<CalibreChapter>();
        foreach (ZipArchiveEntry entry in archive.Entries
                     .Where(entry => entry.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(entry => entry.FullName, StringComparer.Ordinal))
            chapters.Add(ReadChapter(entry, chapters.Count));
        return Book(chapters);
    }

    private static XDocument ReadPackage(ZipArchive archive)
    {
        ZipArchiveEntry? containerEntry = archive.GetEntry("META-INF/container.xml")
            ?? throw new InvalidOperationException("Test EPUB has no container.xml.");
        XDocument container;
        using (Stream stream = containerEntry.Open())
            container = XDocument.Load(stream);
        string packagePath = container.Descendants()
            .First(element => element.Name.LocalName == "rootfile")
            .Attribute("full-path")!.Value;
        ZipArchiveEntry packageEntry = archive.GetEntry(packagePath.Replace('\\', '/'))
            ?? throw new InvalidOperationException($"Test EPUB has no package document '{packagePath}'.");
        XDocument package;
        using (Stream stream = packageEntry.Open())
            package = XDocument.Load(stream);
        return package;
    }

    private static CalibreChapter ReadChapter(ZipArchiveEntry entry, int index)
    {
        XDocument document;
        using (Stream stream = entry.Open())
            document = XDocument.Load(stream);
        XElement body = document.Descendants().First(element => element.Name.LocalName == "body");
        var blocks = new List<string>();
        var current = new StringBuilder();
        Walk(body);
        string text = string.Join("\n\n", blocks);
        string? title = body.Descendants()
            .FirstOrDefault(element => element.Name.LocalName is "h1" or "h2")
            ?.Value.Trim()
            ?? document.Descendants().FirstOrDefault(element => element.Name.LocalName == "head")
                ?.Elements().FirstOrDefault(element => element.Name.LocalName == "title")?.Value.Trim();
        int start = 0;
        return new(index, start, text, string.IsNullOrWhiteSpace(title) ? null : title);

        void Walk(XElement element)
        {
            foreach (XNode node in element.Nodes())
            {
                switch (node)
                {
                    case XText textNode:
                        current.Append(textNode.Value);
                        break;
                    case XElement child when child.Name.LocalName is "script" or "style":
                        break;
                    case XElement child when IsSkipped(child):
                        break;
                    case XElement child when child.Name.LocalName == "br":
                        current.Append('\n');
                        break;
                    case XElement child when child.Name.LocalName == "hr":
                        Flush();
                        blocks.Add("***");
                        break;
                    case XElement child when child.Name.LocalName is "em" or "i":
                        if (!string.IsNullOrWhiteSpace(child.Value))
                        {
                            current.Append('*');
                            Walk(child);
                            current.Append('*');
                        }

                        break;
                    case XElement child when IsBlock(child.Name.LocalName):
                        Flush();
                        Walk(child);
                        Flush();
                        break;
                    case XElement child:
                        Walk(child);
                        break;
                }
            }
        }

        void Flush()
        {
            string block = current.ToString().Trim();
            current.Clear();
            if (block.Length > 0)
                blocks.Add(block);
        }
    }

    private static bool IsSkipped(XElement element)
    {
        string local = element.Name.LocalName;
        string? type = element.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "type")?.Value;
        bool footnote = type is not null
            && type.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Any(token => token is "footnote" or "footnotes" or "noteref");
        if (footnote)
            return true;
        if (local == "sup")
        {
            string marker = element.Value.Trim();
            return marker.Length > 0 && marker.Length <= 4
                && (marker.All(char.IsDigit)
                    || (marker.StartsWith('[') && marker.EndsWith(']'))
                    || marker is "*" or "†" or "‡");
        }

        return false;
    }

    private static bool IsBlock(string localName) =>
        localName is "p" or "div" or "section" or "article" or "blockquote" or "pre"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "li" or "dt" or "dd" or "hr";

    private static List<CalibreChapter> Extracted(EpubPackage package) =>
        package.Chapters
            .Select((chapter, index) => new CalibreChapter(
                index,
                0,
                chapter.Text,
                chapter.Title,
                chapter.Linear,
                chapter.LandmarkTypes))
            .ToList();

    private static ScriptedCalibreBook Book(List<CalibreChapter> chapters, EpubPackage? package = null)
    {
        int start = 0;
        var positioned = new List<CalibreChapter>(chapters.Count);
        foreach (CalibreChapter chapter in chapters)
        {
            positioned.Add(chapter with { Start = start });
            start += chapter.Text.Length + 2;
        }
        return new ScriptedCalibreBook(
            string.Join("\n\n", positioned.Select(chapter => chapter.Text)),
            positioned,
            BookTitle: package?.Title,
            Author: package?.Author,
            Language: package?.Language,
            Publisher: package?.Publisher,
            CoverBytes: package?.Cover?.Bytes,
            CoverMediaType: package?.Cover?.MediaType,
            CoverImagePath: package?.Cover?.Href);
    }
}

internal sealed class TestEpubCalibreImporter : ICalibreImporter
{
    public CalibreImportResult Import(
        string epubPath,
        string workDirectory,
        CancellationToken cancellationToken = default) =>
        new ScriptedCalibreImporter(TestEpubCalibre.Read(epubPath)).Import(epubPath, workDirectory, cancellationToken);
}
