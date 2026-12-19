using System.IO.Compression;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using StoneText.App.Text;

namespace StoneText.App.BookProcessing;

internal sealed record EpubCover(byte[] Bytes, string MediaType, string Href);

internal sealed record EpubTocEntry(string Title, string Href, IReadOnlyList<string> Types);

internal sealed record EpubLandmark(string Type, string Title, string Href);

internal sealed record EpubSpineItem(string Href, string? Id, string? MediaType, bool Linear);

internal sealed record EpubExtractedChapter(
    string Href,
    string? Title,
    string Text,
    bool Linear,
    IReadOnlyList<string> LandmarkTypes);

internal sealed record EpubPackage(
    string? Title,
    string? Author,
    string? Language,
    string? Publisher,
    EpubCover? Cover,
    IReadOnlyList<EpubTocEntry> TocEntries,
    IReadOnlyList<EpubLandmark> Landmarks,
    IReadOnlyList<EpubSpineItem> Spine,
    IReadOnlyList<EpubExtractedChapter> Chapters)
{
    public static EpubPackage Empty { get; } = new(null, null, null, null, null, [], [], [], []);

    internal Dictionary<string, List<string>> LandmarksByHref()
    {
        var landmarksByHref = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (EpubLandmark landmark in Landmarks)
        {
            if (!landmarksByHref.TryGetValue(landmark.Href, out List<string>? types))
                landmarksByHref[landmark.Href] = types = [];
            if (!types.Contains(landmark.Type))
                types.Add(landmark.Type);
        }

        return landmarksByHref;
    }
}

/// <summary>
/// Reads the EPUB package document: OPF metadata and cover, EPUB3 navigation and landmarks with
/// EPUB2 NCX as fallback, spine linearity, and text extracted directly from spine XHTML. A file
/// that is not a readable package yields <see cref="EpubPackage.Empty"/>, and one malformed spine
/// document empties only the extracted chapters, so the caller can fall back to Calibre with the
/// metadata still available.
/// </summary>
internal static partial class EpubPackageReader
{
    public static EpubPackage Read(string epubPath)
    {
        ArgumentNullException.ThrowIfNull(epubPath);
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(epubPath);
            return Read(archive);
        }
        catch (Exception failure) when (failure is InvalidDataException or XmlException or InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            return EpubPackage.Empty;
        }
    }

    private static EpubPackage Read(ZipArchive archive)
    {
        (XElement package, string packagePath) = ReadPackage(archive);
        string packageDirectory = DirectoryOf(packagePath);
        Dictionary<string, ManifestItem> manifest = ReadManifest(package, packageDirectory);
        (string? title, string? author, string? language, string? publisher) = ReadMetadata(package);
        EpubCover? cover = ReadCover(package, manifest, archive);
        IReadOnlyList<EpubSpineItem> spine = ReadSpine(package, manifest, out string? tocId);
        (IReadOnlyList<EpubTocEntry> tocEntries, IReadOnlyList<EpubLandmark> landmarks) =
            ReadNavigation(archive, manifest, tocId);
        var epubPackage = new EpubPackage(title, author, language, publisher, cover, tocEntries, landmarks, spine, []);
        IReadOnlyList<EpubExtractedChapter> chapters = ExtractChapters(
            archive, manifest, spine, tocId, tocEntries, epubPackage.LandmarksByHref());
        return epubPackage with { Chapters = chapters };
    }

    private sealed record ManifestItem(
        string Id,
        string Href,
        string? MediaType,
        IReadOnlyList<string> Properties);

    private static Dictionary<string, ManifestItem> ReadManifest(XElement package, string packageDirectory)
    {
        var manifest = new Dictionary<string, ManifestItem>(StringComparer.Ordinal);
        foreach (XElement item in package.Descendants().Where(element => element.Name.LocalName == "item"))
        {
            string? id = item.Attribute("id")?.Value;
            string? href = item.Attribute("href")?.Value;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(href))
                continue;
            string entryPath;
            try
            {
                entryPath = ResolveEntry(packageDirectory, href);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            manifest[id] = new ManifestItem(
                id,
                entryPath,
                item.Attribute("media-type")?.Value,
                Tokens(item.Attribute("properties")?.Value));
        }

        return manifest;
    }

    private static XElement? FindPackageElement(XElement package, string localName) =>
        package.Elements().FirstOrDefault(element => element.Name.LocalName == localName)
        ?? package.Descendants().FirstOrDefault(element => element.Name.LocalName == localName);

    private static (string? Title, string? Author, string? Language, string? Publisher) ReadMetadata(XElement package)
    {
        XElement? metadata = FindPackageElement(package, "metadata");
        string? Field(string localName) =>
            metadata?.Elements()
                .Where(element => element.Name.LocalName == localName)
                .Select(element => Collapse(element.Value))
                .FirstOrDefault(value => value.Length > 0);
        return (Field("title"), Field("creator"), Field("language"), Field("publisher"));
    }

    private static EpubCover? ReadCover(XElement package, Dictionary<string, ManifestItem> manifest, ZipArchive archive)
    {
        ManifestItem? item = manifest.Values.FirstOrDefault(candidate => candidate.Properties.Contains("cover-image"));
        if (item is null)
        {
            XElement? metadata = FindPackageElement(package, "metadata");
            string? coverId = metadata?.Elements()
                .Where(element => element.Name.LocalName == "meta"
                    && string.Equals(element.Attribute("name")?.Value, "cover", StringComparison.OrdinalIgnoreCase))
                .Select(element => element.Attribute("content")?.Value)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            if (!string.IsNullOrWhiteSpace(coverId))
                manifest.TryGetValue(coverId, out item);
        }

        if (item is null)
            return null;
        try
        {
            ZipArchiveEntry? entry = archive.GetEntry(item.Href);
            if (entry is null)
                return null;
            using Stream stream = entry.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            if (copy.Length == 0)
                return null;
            return new EpubCover(copy.ToArray(), item.MediaType ?? MediaTypeFor(item.Href), item.Href);
        }
        catch (Exception failure) when (failure is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<EpubSpineItem> ReadSpine(
        XElement package,
        Dictionary<string, ManifestItem> manifest,
        out string? tocId)
    {
        XElement? spine = FindPackageElement(package, "spine");
        tocId = spine?.Attribute("toc")?.Value;
        var items = new List<EpubSpineItem>();
        if (spine is null)
            return items;
        foreach (XElement itemref in spine.Elements().Where(element => element.Name.LocalName == "itemref"))
        {
            string? idref = itemref.Attribute("idref")?.Value;
            if (string.IsNullOrWhiteSpace(idref) || !manifest.TryGetValue(idref, out ManifestItem? item))
                continue;
            bool linear = !string.Equals(itemref.Attribute("linear")?.Value, "no", StringComparison.OrdinalIgnoreCase);
            items.Add(new EpubSpineItem(item.Href, item.Id, item.MediaType, linear));
        }

        return items;
    }

    private static (IReadOnlyList<EpubTocEntry> Toc, IReadOnlyList<EpubLandmark> Landmarks) ReadNavigation(
        ZipArchive archive,
        Dictionary<string, ManifestItem> manifest,
        string? tocId)
    {
        ManifestItem? navItem = manifest.Values.FirstOrDefault(candidate => candidate.Properties.Contains("nav"));
        IReadOnlyList<EpubLandmark> landmarks = [];
        if (navItem is not null && archive.GetEntry(navItem.Href) is { } navEntry)
        {
            try
            {
                (IReadOnlyList<EpubTocEntry> navToc, landmarks) = ReadNavDocument(archive, navEntry);
                if (navToc.Count > 0)
                    return (navToc, landmarks);
            }
            catch (Exception failure) when (failure is InvalidDataException or XmlException or InvalidOperationException
                or IOException or UnauthorizedAccessException)
            {
                // A broken navigation document leaves the NCX as the title source.
            }
        }

        List<EpubTocEntry> ncx = [];
        if (!string.IsNullOrWhiteSpace(tocId)
            && manifest.TryGetValue(tocId, out ManifestItem? ncxItem)
            && archive.GetEntry(ncxItem.Href) is { } ncxEntry)
        {
            try
            {
                ncx = ReadNcx(archive, ncxEntry);
            }
            catch (Exception failure) when (failure is InvalidDataException or XmlException or InvalidOperationException
                or IOException or UnauthorizedAccessException)
            {
                ncx = [];
            }
        }

        return (ncx, landmarks);
    }

    private static (IReadOnlyList<EpubTocEntry> Toc, IReadOnlyList<EpubLandmark> Landmarks) ReadNavDocument(
        ZipArchive archive,
        ZipArchiveEntry navEntry)
    {
        XDocument navigation = Load(navEntry);
        string navigationDirectory = DirectoryOf(navEntry.FullName);
        var toc = new List<EpubTocEntry>();
        var landmarks = new List<EpubLandmark>();
        foreach (XElement nav in navigation.Descendants().Where(element => element.Name.LocalName == "nav"))
        {
            string[] navTypes = OpsTypes(nav);
            bool isToc = navTypes.Contains("toc");
            bool isLandmarks = navTypes.Contains("landmarks");
            if (!isToc && !isLandmarks)
                continue;
            foreach (XElement anchor in nav.Descendants().Where(element => element.Name.LocalName == "a"))
            {
                string href = anchor.Attribute("href")?.Value ?? "";
                string title = Collapse(anchor.Value);
                if (title.Length == 0 || href.Length == 0)
                    continue;
                string entryPath;
                try
                {
                    entryPath = ResolveEntry(navigationDirectory, href);
                }
                catch (InvalidDataException)
                {
                    continue;
                }

                if (entryPath.Length == 0 || archive.GetEntry(entryPath) is null)
                    continue;
                if (isToc)
                    toc.Add(new EpubTocEntry(title, entryPath, OpsTypes(anchor)));
                if (isLandmarks)
                {
                    string[] types = OpsTypes(anchor);
                    if (types.Length == 0 && anchor.Parent is { } parent && parent.Name.LocalName == "li")
                        types = OpsTypes(parent);
                    foreach (string type in types)
                        landmarks.Add(new EpubLandmark(type, title, entryPath));
                }
            }
        }

        return (toc, landmarks);
    }

    /// <summary>Keeps points whose target file still exists. Deleted documents leave stale
    /// navigation entries behind; their titles cannot occur in the converted text.</summary>
    private static List<EpubTocEntry> ReadNcx(ZipArchive archive, ZipArchiveEntry ncxEntry)
    {
        XDocument navigation = Load(ncxEntry);
        string navigationDirectory = DirectoryOf(ncxEntry.FullName);
        var entries = new List<EpubTocEntry>();
        foreach (XElement point in navigation.Descendants().Where(element => element.Name.LocalName == "navPoint"))
        {
            string? title = point.Elements().FirstOrDefault(element => element.Name.LocalName == "navLabel") is { } label
                ? Collapse(label.Elements().FirstOrDefault(element => element.Name.LocalName == "text")?.Value ?? "")
                : "";
            string? source = point.Elements().FirstOrDefault(element => element.Name.LocalName == "content")?.Attribute("src")?.Value;
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(source))
                continue;
            string entryPath;
            try
            {
                entryPath = ResolveEntry(navigationDirectory, source);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            if (entryPath.Length > 0 && archive.GetEntry(entryPath) is not null)
                entries.Add(new EpubTocEntry(title, entryPath, []));
        }

        return entries;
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
                return (Load(archive.GetEntry(path)
                    ?? throw new InvalidDataException("The EPUB package document is missing.")).Root!, path);
            }
        }

        ZipArchiveEntry? package = archive.Entries.FirstOrDefault(entry =>
            entry.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
        return package is null
            ? throw new InvalidDataException("The EPUB package document is missing.")
            : (Load(package).Root!, package.FullName);
    }

    private static string DirectoryOf(string path) =>
        path.Contains('/') ? path[..(path.LastIndexOf('/') + 1)] : "";

    private static string[] OpsTypes(XElement element) =>
        Tokens(element.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "type")?.Value);

    private static string[] Tokens(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(token => token.Trim().ToLowerInvariant())
                .Where(token => token.Length > 0)
                .ToArray();

    private static string Collapse(string text)
    {
        var collapsed = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (UnicodeText.IsInvisible(rune))
                continue;
            if (Rune.IsWhiteSpace(rune))
            {
                pendingSpace = collapsed.Length > 0;
            }
            else
            {
                if (pendingSpace)
                    collapsed.Append(' ');
                pendingSpace = false;
                collapsed.Append(rune);
            }
        }

        return collapsed.ToString();
    }

    private static string NormalizeLines(string text)
    {
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var normalized = new List<string>(lines.Length);
        foreach (string line in lines)
            normalized.Add(Collapse(line));
        int start = 0;
        while (start < normalized.Count && normalized[start].Length == 0) start++;
        int end = normalized.Count;
        while (end > start && normalized[end - 1].Length == 0) end--;
        return string.Join("\n", normalized.GetRange(start, end - start));
    }

    private static string MediaTypeFor(string href) =>
        Path.GetExtension(href).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".xhtml" => "application/xhtml+xml",
            ".html" or ".htm" => "text/html",
            _ => "application/octet-stream",
        };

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
