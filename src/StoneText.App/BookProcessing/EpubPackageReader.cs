using System.IO.Compression;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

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
internal static class EpubPackageReader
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

    private static List<EpubExtractedChapter> ExtractChapters(
        ZipArchive archive,
        Dictionary<string, ManifestItem> manifest,
        IReadOnlyList<EpubSpineItem> spine,
        string? tocId,
        IReadOnlyList<EpubTocEntry> tocEntries,
        Dictionary<string, List<string>> landmarksByHref)
    {
        var tocByHref = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (EpubTocEntry entry in tocEntries)
            tocByHref.TryAdd(entry.Href, entry.Title);

        var chapters = new List<EpubExtractedChapter>();
        foreach (EpubSpineItem item in spine)
        {
            if (!IsTextDocument(item))
                continue;
            if (item.Id is not null
                && manifest.TryGetValue(item.Id, out ManifestItem? manifestItem)
                && (manifestItem.Properties.Contains("nav") || string.Equals(item.Id, tocId, StringComparison.Ordinal)))
                continue;
            ZipArchiveEntry? entry = archive.GetEntry(item.Href);
            if (entry is null)
                continue;
            EpubExtractedChapter? chapter;
            try
            {
                chapter = ExtractChapter(entry, item, tocByHref, landmarksByHref);
            }
            catch (Exception failure) when (failure is InvalidDataException or XmlException or InvalidOperationException
                or IOException or UnauthorizedAccessException)
            {
                // One malformed spine document discards direct extraction for the whole book.
                return [];
            }

            if (chapter is not null)
                chapters.Add(chapter);
        }

        return chapters;
    }

    private static bool IsTextDocument(EpubSpineItem item)
    {
        string mediaType = item.MediaType ?? MediaTypeFor(item.Href);
        if (mediaType.Contains("xhtml", StringComparison.OrdinalIgnoreCase)
            || mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            return true;
        return item.Href.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
            || item.Href.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || item.Href.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
    }

    private static EpubExtractedChapter? ExtractChapter(
        ZipArchiveEntry entry,
        EpubSpineItem item,
        Dictionary<string, string> tocByHref,
        Dictionary<string, List<string>> landmarksByHref)
    {
        XDocument document = Load(entry);
        XElement? body = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "body");
        if (body is null)
            return null;
        var blocks = new List<string>();
        var current = new StringBuilder();
        bool pendingSpace = false;
        int italicDepth = 0;
        string? headingTitle = null;
        int headingBlockIndex = -1;
        Walk(body);
        Flush();
        if (!HasReadableBody(blocks, headingBlockIndex))
            return null;
        string? title = headingTitle;
        if (string.IsNullOrEmpty(title))
            tocByHref.TryGetValue(item.Href, out title);
        if (string.IsNullOrEmpty(title))
        {
            title = document.Descendants()
                .Where(element => element.Name.LocalName == "head")
                .SelectMany(element => element.Elements().Where(child => child.Name.LocalName == "title"))
                .Select(element => Collapse(element.Value))
                .FirstOrDefault(value => value.Length > 0);
        }

        IReadOnlyList<string> landmarkTypes = landmarksByHref.TryGetValue(item.Href, out List<string>? types)
            ? types
            : [];
        return new EpubExtractedChapter(item.Href, title, string.Join("\n\n", blocks), item.Linear, landmarkTypes);

        void Walk(XElement element)
        {
            if (IsSkipped(element))
            {
                if (IsRawUrlAnchor(element))
                {
                    while (current.Length > 0 && current[^1] == ' ')
                        current.Length--;
                    pendingSpace = true;
                }

                return;
            }

            string local = element.Name.LocalName;
            if (local == "hr")
            {
                Flush();
                blocks.Add("***");
                return;
            }

            if (local == "br")
            {
                AppendNewline();
                return;
            }

            if (local is "em" or "i")
            {
                if (italicDepth == 0)
                {
                    int italicStart = current.Length;
                    italicDepth++;
                    WalkChildren(element);
                    italicDepth--;
                    WrapItalic(current, italicStart);
                }
                else
                    WalkChildren(element);

                return;
            }

            if (local == "pre")
            {
                Flush();
                var preText = new StringBuilder();
                AppendPre(element, preText);
                string pre = NormalizeLines(preText.ToString());
                if (pre.Length > 0)
                    blocks.Add(pre);
                return;
            }

            if (local is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
            {
                Flush();
                int blockIndex = blocks.Count;
                WalkChildren(element);
                Flush();
                if (headingTitle is null)
                {
                    headingTitle = Collapse(element.Value);
                    headingBlockIndex = blockIndex < blocks.Count ? blockIndex : -1;
                }

                return;
            }

            if (IsBlock(local))
            {
                Flush();
                WalkChildren(element);
                Flush();
                return;
            }

            if (local is "td" or "th")
                current.Append(' ');
            WalkChildren(element);
            if (local is "td" or "th")
                current.Append(' ');
        }

        void WalkChildren(XElement element)
        {
            foreach (XNode node in element.Nodes())
            {
                switch (node)
                {
                    case XText text:
                        AppendInline(text.Value);
                        break;
                    case XElement child:
                        Walk(child);
                        break;
                }
            }
        }

        void AppendPre(XElement element, StringBuilder builder, int italicDepth = 0)
        {
            foreach (XNode node in element.Nodes())
            {
                switch (node)
                {
                    case XText text:
                        foreach (Rune rune in text.Value.EnumerateRunes())
                            if (!IsInvisible(rune))
                                builder.Append(rune);

                        break;
                    case XElement child when IsSkipped(child):
                        if (IsRawUrlAnchor(child) && builder.Length > 0
                            && !char.IsWhiteSpace(builder[^1]))
                            builder.Append(' ');

                        break;
                    case XElement child when child.Name.LocalName == "br":
                        builder.Append('\n');
                        break;
                    case XElement child when child.Name.LocalName is "em" or "i":
                        if (italicDepth == 0)
                        {
                            int italicStart = builder.Length;
                            AppendPre(child, builder, italicDepth + 1);
                            WrapItalic(builder, italicStart);
                        }
                        else
                            AppendPre(child, builder, italicDepth);

                        break;
                    case XElement child:
                        AppendPre(child, builder, italicDepth);
                        break;
                }
            }
        }

        void Flush()
        {
            string block = NormalizeLines(current.ToString());
            current.Clear();
            if (block.Length > 0)
                blocks.Add(block);
        }

        void AppendInline(string text)
        {
            foreach (Rune rune in text.EnumerateRunes())
            {
                if (IsInvisible(rune))
                    continue;
                bool separate = pendingSpace && !Rune.IsWhiteSpace(rune);
                pendingSpace = false;
                if (separate && current.Length > 0 && current[^1] is not (' ' or '\n')
                    && !(rune.Value <= char.MaxValue && char.IsPunctuation((char)rune.Value)))
                    current.Append(' ');
                if (Rune.IsWhiteSpace(rune))
                {
                    if (current.Length > 0 && current[^1] is not (' ' or '\n'))
                        current.Append(' ');
                }
                else
                {
                    current.Append(rune);
                }
            }
        }

        void AppendNewline()
        {
            if (current.Length > 0 && current[^1] != '\n')
                current.Append('\n');
        }
    }

    private static bool HasReadableBody(List<string> blocks, int headingBlockIndex) =>
        blocks.Where((_, index) => index != headingBlockIndex)
            .Any(block => block.Any(char.IsLetterOrDigit));

    private static readonly string[] RawUrlPrefixes = ["http://", "https://", "www.", "mailto:"];

    private static bool IsRawUrlAnchor(XElement element)
    {
        if (element.Name.LocalName != "a" || element.Attribute("href") is null)
            return false;
        string text = Collapse(element.Value);
        return !text.Contains(' ')
            && RawUrlPrefixes.Any(prefix => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSkipped(XElement element)
    {
        string local = element.Name.LocalName;
        if (IsRawUrlAnchor(element))
            return true;
        if (local is "script" or "style" or "nav" or "img" or "image" or "svg" or "video"
            or "audio" or "source" or "track" or "map" or "object" or "embed" or "iframe")
            return true;
        string[] types = OpsTypes(element);
        if (types.Contains("footnote") || types.Contains("footnotes"))
            return true;
        if (types.Contains("noteref"))
            return true;
        if (local == "sup")
        {
            string marker = Collapse(element.Value);
            return marker.Length > 0
                && marker.Length <= 4
                && (marker.All(char.IsDigit)
                    || (marker.StartsWith('[') && marker.EndsWith(']'))
                    || marker is "*" or "†" or "‡");
        }

        return false;
    }

    private static void WrapItalic(StringBuilder builder, int start)
    {
        int innerStart = start;
        while (innerStart < builder.Length && char.IsWhiteSpace(builder[innerStart]))
            innerStart++;
        int innerEnd = builder.Length;
        while (innerEnd > innerStart && char.IsWhiteSpace(builder[innerEnd - 1]))
            innerEnd--;
        if (innerStart < innerEnd)
            builder.Insert(innerEnd, '*').Insert(innerStart, '*');
    }

    private static bool IsInvisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.PrivateUse
        || (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control && !Rune.IsWhiteSpace(rune));

    private static bool IsBlock(string localName) =>
        localName is "p" or "div" or "section" or "article" or "blockquote" or "ul" or "ol" or "dl"
            or "li" or "dt" or "dd" or "figure" or "figcaption" or "table" or "thead" or "tbody"
            or "tfoot" or "tr" or "header" or "footer" or "main" or "aside" or "form" or "fieldset";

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
            if (IsInvisible(rune))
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
