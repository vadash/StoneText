using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace StoneText.App.BookProcessing;

/// <summary>
/// Extracts an EPUB into the conversion-owned area and reads chapters as spine XHTML documents in
/// spine order. The table of contents, headings, and file names never reorder, merge, or split
/// chapters. Hostile archive paths and external XML resources are rejected instead of followed.
/// </summary>
public static class EpubImporter
{
    public const string XhtmlMediaType = "application/xhtml+xml";

    public static IReadOnlyList<Chapter> Import(string epubPath, string extractionRoot)
    {
        // Normalize once before any containment comparison: a data root configured with forward
        // slashes must not make the archive's own extraction area look outside the root.
        extractionRoot = Path.GetFullPath(extractionRoot);
        Directory.CreateDirectory(extractionRoot);
        Extract(epubPath, extractionRoot);
        string packagePath = ResolvePackagePath(epubPath, extractionRoot);
        return ReadChapters(epubPath, extractionRoot, packagePath);
    }

    private static void Extract(string epubPath, string extractionRoot)
    {
        string rootPrefix = RootPrefix(extractionRoot);
        try
        {
            using FileStream source = File.Open(epubPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(source, ZipArchiveMode.Read);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string? destination = SafeEntryDestination(extractionRoot, rootPrefix, entry.FullName);
                if (destination is null)
                    continue;
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                // overwrite: false keeps the extraction append-only inside the fresh owned tree.
                entry.ExtractToFile(destination, overwrite: false);
            }
        }
        catch (ImportFailedException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            throw new ImportFailedException($"Not a valid EPUB archive (corrupt or not a ZIP container): {epubPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new ImportFailedException($"EPUB extraction failed: {epubPath} ({ex.Message})");
        }
    }

    private static string? SafeEntryDestination(string extractionRoot, string rootPrefix, string entryName)
    {
        string normalized = entryName.Replace('\\', '/');
        if (normalized.Contains(':'))
            throw new ImportFailedException($"EPUB contains an unsafe archive path: {entryName}");

        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return null;
        foreach (string segment in segments)
        {
            if (segment == "..")
                throw new ImportFailedException($"EPUB contains an unsafe archive path: {entryName}");
        }

        string full = Path.GetFullPath(Path.Combine(extractionRoot, string.Join(Path.DirectorySeparatorChar, segments)));
        if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new ImportFailedException($"EPUB contains an unsafe archive path: {entryName}");
        return full;
    }

    private static string ResolvePackagePath(string epubPath, string extractionRoot)
    {
        string containerPath = Path.Combine(extractionRoot, "META-INF", "container.xml");
        if (!File.Exists(containerPath))
            throw new ImportFailedException($"EPUB package description META-INF/container.xml is missing: {epubPath}");

        XDocument container = LoadXml(containerPath, $"EPUB package description META-INF/container.xml is malformed: {epubPath}");
        string? declaredPath = container.Descendants()
            .Where(element => element.Name.LocalName == "rootfile")
            .Attributes("full-path")
            .FirstOrDefault()
            ?.Value;
        if (string.IsNullOrWhiteSpace(declaredPath))
            throw new ImportFailedException($"EPUB package file is not declared in META-INF/container.xml: {epubPath}");

        string decodedPackagePath = SafeDecodedPath(declaredPath, declaredPath);
        string packagePath = Path.GetFullPath(Path.Combine(
            extractionRoot, decodedPackagePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!packagePath.StartsWith(RootPrefix(extractionRoot), StringComparison.OrdinalIgnoreCase))
            throw new ImportFailedException($"EPUB package file lies outside the archive: {declaredPath}");
        if (!File.Exists(packagePath))
            throw new ImportFailedException($"EPUB package file is missing: {declaredPath}");
        return packagePath;
    }

    private static IReadOnlyList<Chapter> ReadChapters(string epubPath, string extractionRoot, string packagePath)
    {
        XDocument package = LoadXml(packagePath, $"EPUB package document is malformed: {epubPath}");

        var manifestItems = new Dictionary<string, (string Href, string? MediaType)>(StringComparer.Ordinal);
        XElement? manifest = package.Descendants().FirstOrDefault(element => element.Name.LocalName == "manifest");
        if (manifest is not null)
        {
            foreach (XElement item in manifest.Elements().Where(element => element.Name.LocalName == "item"))
            {
                string? id = item.Attribute("id")?.Value;
                string? href = item.Attribute("href")?.Value;
                if (id is not null && href is not null)
                    manifestItems[id] = (href, item.Attribute("media-type")?.Value);
            }
        }

        XElement? spine = package.Descendants().FirstOrDefault(element => element.Name.LocalName == "spine");
        if (spine is null)
            throw new ImportFailedException($"EPUB spine is missing: {epubPath}");

        string packageDirectory = Path.GetDirectoryName(packagePath)!;
        var spineDocuments = new List<(string Href, string Path)>();
        foreach (XElement itemref in spine.Elements().Where(element => element.Name.LocalName == "itemref"))
        {
            string? idref = itemref.Attribute("idref")?.Value;
            if (idref is null)
                continue;
            if (!manifestItems.TryGetValue(idref, out (string Href, string? MediaType) item))
                throw new ImportFailedException($"EPUB spine references missing manifest item '{idref}': {epubPath}");
            if (!string.Equals(item.MediaType, XhtmlMediaType, StringComparison.OrdinalIgnoreCase))
                continue;

            string documentPath = ResolveInside(extractionRoot, packageDirectory, item.Href);
            if (!File.Exists(documentPath))
                throw new ImportFailedException($"EPUB spine document is missing: {item.Href}");
            spineDocuments.Add((item.Href, documentPath));
        }

        if (spineDocuments.Count == 0)
            throw new ImportFailedException($"EPUB has no usable XHTML spine documents: {epubPath}");

        var chapters = new List<Chapter>(spineDocuments.Count);
        for (int index = 0; index < spineDocuments.Count; index++)
        {
            (string href, string path) = spineDocuments[index];
            XDocument document = LoadXml(path, $"EPUB spine document is malformed: {href}");
            chapters.Add(new Chapter(index, href, ExtractText(document), ExtractTitle(document)));
        }
        return chapters;
    }

    /// <summary>
    /// Resolves a manifest href to a file inside the extraction root. The href is a URI relative
    /// to the package document: the fragment is stripped before percent-decoding, so '%23' stays
    /// a literal '#'. Containment is validated on the DECODED path, so encoded escapes buy
    /// nothing: external URLs, rooted/drive/device forms, traversal, and control characters are
    /// rejected, while valid escaped names ('%20', unicode) resolve to their real documents.
    /// </summary>
    private static string ResolveInside(string extractionRoot, string baseDirectory, string href)
    {
        string decoded = SafeDecodedPath(href, href);
        string full = Path.GetFullPath(Path.Combine(baseDirectory, decoded.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(RootPrefix(extractionRoot), StringComparison.OrdinalIgnoreCase))
            throw new ImportFailedException($"EPUB references a path outside the archive: {href}");
        return full;
    }

    /// <summary>
    /// Decodes one archive URI path and rejects anything that is not a relative path into the
    /// archive. Validation runs on the decoded text, and every hostile shape gets the same
    /// visible failure naming the original reference.
    /// </summary>
    private static string SafeDecodedPath(string href, string reference)
    {
        // The fragment separator is matched before percent-decoding: '%23' is a literal '#'.
        int fragment = href.IndexOf('#', StringComparison.Ordinal);
        string path = fragment >= 0 ? href[..fragment] : href;
        string decoded = Uri.UnescapeDataString(path).Replace('\\', '/');

        ImportFailedException Reject() => new($"EPUB references a path outside the archive: {reference}");

        if (decoded.Length == 0 || decoded.StartsWith('/'))
            throw Reject();
        if (decoded.Any(char.IsControl))
            throw Reject();
        int schemeColon = decoded.IndexOf(':');
        int firstSlash = decoded.IndexOf('/');
        // A colon in the first path segment is a URI scheme (http:, file:) or a drive letter.
        if (schemeColon >= 0 && (firstSlash < 0 || schemeColon < firstSlash))
            throw Reject();
        foreach (string segment in decoded.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
                continue;
            // '..' escapes the root; ':' after decoding is a drive or NTFS device separator.
            if (segment == ".." || segment.Contains(':'))
                throw Reject();
        }
        return decoded;
    }

    /// <summary>
    /// Chapter speech text is the document's body content. Head/title and script/style subtrees
    /// are document metadata or code, never speech, and are excluded; body content — including
    /// headings and footnotes — is kept. Text nodes are concatenated exactly as they appear in
    /// document order: no normalization, no invented separators, no removal.
    /// </summary>
    private static string ExtractText(XDocument document)
    {
        XElement? body = document.Root?
            .Elements()
            .FirstOrDefault(element => element.Name.LocalName == "body");
        XElement? scope = body ?? document.Root;
        if (scope is null)
            return string.Empty;
        var text = new StringBuilder();
        AppendText(scope, text);
        return text.ToString();
    }

    /// <summary>
    /// The document's head title, trimmed, or null when the head has no title or the title is
    /// empty. Only the head is read: a title element inside the body is content, not metadata.
    /// </summary>
    private static string? ExtractTitle(XDocument document)
    {
        string? title = document.Root?
            .Elements()
            .FirstOrDefault(element => element.Name.LocalName == "head")?
            .Elements()
            .FirstOrDefault(element => element.Name.LocalName == "title")?
            .Value
            .Trim();
        return string.IsNullOrEmpty(title) ? null : title;
    }

    private static void AppendText(XElement element, StringBuilder text)
    {
        foreach (XNode node in element.Nodes())
        {
            if (node is XElement child)
            {
                if (child.Name.LocalName is "script" or "style")
                    continue;
                AppendText(child, text);
            }
            else if (node is XText value)
            {
                text.Append(value.Value);
            }
        }
    }

    private static XDocument LoadXml(string path, string failureMessage)
    {
        // XmlResolver null and DTD ignored: no external or file-based XML resource is ever fetched;
        // an unresolved entity reference fails the document instead of reaching the network or disk.
        var settings = new XmlReaderSettings
        {
            XmlResolver = null,
            DtdProcessing = DtdProcessing.Ignore,
        };
        try
        {
            using XmlReader reader = XmlReader.Create(path, settings);
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new ImportFailedException($"{failureMessage} ({ex.Message})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImportFailedException($"{failureMessage} ({ex.Message})");
        }
    }

    private static string RootPrefix(string extractionRoot) =>
        extractionRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
}
