using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace StoneText.App.BookProcessing;

/// <summary>Reads optional EPUB navigation titles in document order for Calibre TXT splitting.</summary>
internal static class EpubNavigation
{
    public static IReadOnlyList<string> ReadChapterTitles(string epubPath)
    {
        ArgumentNullException.ThrowIfNull(epubPath);
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(epubPath);
            (XElement package, string packagePath) = ReadPackage(archive);
            string? tocId = Element(package, "spine")?.Attribute("toc")?.Value;
            if (string.IsNullOrWhiteSpace(tocId))
                return [];
            XElement? tocItem = package.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "item" && element.Attribute("id")?.Value == tocId);
            string? tocHref = tocItem?.Attribute("href")?.Value;
            if (string.IsNullOrWhiteSpace(tocHref))
                return [];
            string packageDirectory = packagePath.Contains('/') ? packagePath[..(packagePath.LastIndexOf('/') + 1)] : "";
            ZipArchiveEntry tocEntry = archive.GetEntry(ResolveEntry(packageDirectory, tocHref))
                ?? throw new InvalidDataException("The EPUB navigation document is missing.");
            XDocument navigation = Load(tocEntry);
            string navigationDirectory = tocEntry.FullName.Contains('/')
                ? tocEntry.FullName[..(tocEntry.FullName.LastIndexOf('/') + 1)]
                : "";
            return navigation.Descendants()
                .Where(element => element.Name.LocalName == "navPoint")
                .Select(point => (
                    Title: Element(point, "navLabel") is { } label ? Element(label, "text")?.Value : null,
                    Source: point.Elements().FirstOrDefault(element => element.Name.LocalName == "content")?.Attribute("src")?.Value))
                .Where(point => !string.IsNullOrWhiteSpace(point.Title))
                .Where(point => HasEntry(archive, navigationDirectory, point.Source))
                .Select(point => point.Title!.Trim())
                .ToArray();
        }
        catch (Exception failure) when (failure is InvalidDataException or XmlException or InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            // Navigation is an optional source of split points. Calibre detection remains the fallback.
            return [];
        }
    }

    /// <summary>Keeps points whose target file still exists. Deleted documents leave stale
    /// navigation entries behind; their titles cannot occur in the converted text.</summary>
    private static bool HasEntry(ZipArchive archive, string navigationDirectory, string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return true;
        try
        {
            return archive.GetEntry(ResolveEntry(navigationDirectory, source)) is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static (XElement Package, string PackagePath) ReadPackage(ZipArchive archive)
    {
        ZipArchiveEntry? container = archive.GetEntry("META-INF/container.xml");
        if (container is not null)
        {
            XDocument document = Load(container);
            string? rootFile = document.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
            if (!string.IsNullOrWhiteSpace(rootFile))
            {
                string path = ResolveEntry("", rootFile);
                return (Load(archive.GetEntry(path) ?? throw new InvalidDataException("The EPUB package document is missing.")).Root!, path);
            }
        }

        ZipArchiveEntry? package = archive.Entries.FirstOrDefault(entry =>
            entry.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
        return package is null
            ? throw new InvalidDataException("The EPUB package document is missing.")
            : (Load(package).Root!, package.FullName);
    }

    private static XElement? Element(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(element => element.Name.LocalName == localName);

    private static XDocument Load(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        return Load(stream);
    }

    private static XDocument Load(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
        };
        using XmlReader reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader);
    }

    private static string ResolveEntry(string basePath, string href)
    {
        string path = Uri.UnescapeDataString(href.Split('#', 2)[0]);
        var segments = new List<string>();
        foreach (string segment in (basePath + path).Split('/'))
        {
            if (segment is "" or ".")
                continue;
            if (segment == "..")
            {
                if (segments.Count == 0)
                    throw new InvalidDataException("The EPUB navigation path leaves the archive.");
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        return string.Join('/', segments);
    }
}
