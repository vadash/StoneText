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

    private static List<Chapter> ReadChapters(string epubPath, string extractionRoot, string packagePath)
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
            (string text, IReadOnlyList<int> paragraphBreaks) = ExtractContent(document);
            chapters.Add(new Chapter(index, href, text, ExtractTitle(document), paragraphBreaks));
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
    /// Paragraph breaks are recorded beside the text, never inside it: after a block-level element
    /// that contributed text, and after a run of two or more line breaks separated only by
    /// whitespace. A pending break lands where the next content starts, so it falls in the gap a
    /// chunk boundary would occupy. A single line break is a line break, not a paragraph.
    /// </summary>
    private static (string Text, IReadOnlyList<int> ParagraphBreaks) ExtractContent(XDocument document)
    {
        XElement? body = document.Root?
            .Elements()
            .FirstOrDefault(element => element.Name.LocalName == "body");
        XElement? scope = body ?? document.Root;
        if (scope is null)
            return (string.Empty, []);
        var text = new StringBuilder();
        var breaks = new List<int>();
        bool pendingBreak = false;
        AppendText(scope, text, breaks, ref pendingBreak);
        FlushBreak(text, breaks, ref pendingBreak);
        return (text.ToString(), breaks);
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

    private static void AppendText(XElement element, StringBuilder text, List<int> breaks, ref bool pendingBreak)
    {
        int lineBreakRun = 0;
        foreach (XNode node in element.Nodes())
        {
            if (node is XElement child)
            {
                string name = child.Name.LocalName;
                if (name is "script" or "style")
                    continue;
                if (name == "br")
                {
                    lineBreakRun++;
                    if (lineBreakRun >= 2)
                        pendingBreak = true;
                    continue;
                }
                lineBreakRun = 0;
                FlushBreak(text, breaks, ref pendingBreak);
                int before = text.Length;
                bool childPending = false;
                AppendText(child, text, breaks, ref childPending);
                if ((IsBlockLevel(name) && text.Length > before) || childPending)
                    pendingBreak = true;
            }
            else if (node is XText value)
            {
                if (string.IsNullOrWhiteSpace(value.Value))
                {
                    text.Append(value.Value);
                    continue;
                }
                lineBreakRun = 0;
                AppendContent(value.Value, text, breaks, ref pendingBreak);
            }
        }
    }

    private static void AppendContent(string value, StringBuilder text, List<int> breaks, ref bool pendingBreak)
    {
        if (!pendingBreak)
        {
            text.Append(value);
            return;
        }
        int contentStart = 0;
        while (contentStart < value.Length && char.IsWhiteSpace(value[contentStart]))
            contentStart++;
        text.Append(value, 0, contentStart);
        FlushBreak(text, breaks, ref pendingBreak);
        text.Append(value, contentStart, value.Length - contentStart);
    }

    private static void FlushBreak(StringBuilder text, List<int> breaks, ref bool pendingBreak)
    {
        if (!pendingBreak)
            return;
        pendingBreak = false;
        if (text.Length == 0 || (breaks.Count > 0 && breaks[^1] == text.Length))
            return;
        breaks.Add(text.Length);
    }

    private static bool IsBlockLevel(string localName) =>
        localName is "p" or "div" or "section" or "article" or "blockquote" or "pre"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "li" or "dt" or "dd" or "hr";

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
