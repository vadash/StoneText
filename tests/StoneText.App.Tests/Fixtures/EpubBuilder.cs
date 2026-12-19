using System.IO.Compression;
using System.Text;

namespace StoneText.App.Tests.Fixtures;

/// <summary>
/// Builds small deterministic EPUB zips for tests. Defaults deliberately conflict: the TOC lists
/// documents in reverse insertion order and each document carries its own title and heading, so a
/// spine-order import proves it ignores all three.
/// </summary>
internal sealed class EpubBuilder
{
    private const string OpfHref = "OEBPS/content.opf";

    private readonly List<(string EntryName, string Document, string ManifestHref)> _documents = [];
    private readonly List<(string Href, string MediaType)> _manifestOnlyRefs = [];
    private readonly List<(string Href, string MediaType)> _resources = [];
    private readonly List<(string Name, string Content)> _rawEntries = [];
    private readonly List<(string Href, string Title)> _navEntries = [];
    private readonly List<(string Type, string Href, string Title)> _landmarks = [];
    private readonly HashSet<string> _nonLinear = new(StringComparer.Ordinal);
    private List<string>? _spineHrefs;
    private List<string>? _tocHrefs;
    private bool _omitContainer;
    private bool _omitSpine;
    private string _title = "Fixture Book";
    private string _identifier = "urn:uuid:00000000-0000-0000-0000-000000000001";
    private string? _author;
    private string _language = "en";
    private string? _publisher;
    private (string Href, string MediaType, byte[] Bytes, bool LegacyMeta)? _cover;

    public static EpubBuilder Book() => new();

    /// <summary>
    /// Overrides the deliberately conflicting default metadata. The title appears in both the
    /// package metadata and the NCX docTitle, so tests can prove neither is trusted.
    /// </summary>
    public EpubBuilder WithMetadata(
        string title,
        string identifier,
        string? author = null,
        string? language = null,
        string? publisher = null)
    {
        _title = title;
        _identifier = identifier;
        _author = author;
        _language = language ?? "en";
        _publisher = publisher;
        return this;
    }

    public EpubBuilder AddCover(string href, string mediaType, string content, bool legacyMeta = false)
    {
        _cover = (href, mediaType, new UTF8Encoding(false).GetBytes(content), legacyMeta);
        return this;
    }

    public EpubBuilder AddNavEntry(string href, string title)
    {
        _navEntries.Add((href, title));
        return this;
    }

    public EpubBuilder AddLandmark(string type, string href, string title)
    {
        _landmarks.Add((type, href, title));
        return this;
    }

    public EpubBuilder WithNonLinear(params string[] hrefs)
    {
        foreach (string href in hrefs)
            _nonLinear.Add(href);
        return this;
    }

    public EpubBuilder AddChapter(string href, string text, string? manifestHref = null)
    {
        string document =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Ignored Title</title></head><body><h1>Ignored Heading</h1><p>
            """ + text + """
            </p></body></html>
            """;
        _documents.Add((href, document, manifestHref ?? href));
        return this;
    }

    /// <summary>
    /// Adds a document whose body is one heading followed by one paragraph per entry. Paragraphs are
    /// separated by a newline text node exactly like the former in-smoke writer, so the importer's
    /// verbatim text concatenation keeps paragraph boundaries; the heading stays adjacent to the
    /// first paragraph. Paragraph text is XML-escaped.
    /// </summary>
    public EpubBuilder AddChapterParagraphs(string href, string heading, IReadOnlyList<string> paragraphs)
    {
        var body = new StringBuilder();
        body.Append("<h1>").Append(EscapeXml(heading)).Append("</h1>");
        for (int index = 0; index < paragraphs.Count; index++)
        {
            if (index > 0)
                body.Append('\n');
            body.Append("<p>").Append(EscapeXml(paragraphs[index])).Append("</p>");
        }
        string document =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Ignored Title</title></head><body>"
            + body + "</body></html>";
        _documents.Add((href, document, href));
        return this;
    }

    /// <summary>
    /// Adds a manifest item with no stored document, included in the spine in insertion order
    /// after all stored documents. Used for hostile references the importer must reject.
    /// </summary>
    public EpubBuilder AddManifestReference(string href, string mediaType = XhtmlMediaType)
    {
        _manifestOnlyRefs.Add((href, mediaType));
        return this;
    }

    public EpubBuilder AddRawDocument(string href, string xhtmlDocument)
    {
        _documents.Add((href, xhtmlDocument, href));
        return this;
    }

    public EpubBuilder AddResource(string href, string mediaType)
    {
        _resources.Add((href, mediaType));
        return this;
    }

    public EpubBuilder AddRawEntry(string name, string content)
    {
        _rawEntries.Add((name, content));
        return this;
    }

    public EpubBuilder SetSpineOrder(params string[] hrefs)
    {
        _spineHrefs = [.. hrefs];
        return this;
    }

    public EpubBuilder SetTocOrder(params string[] hrefs)
    {
        _tocHrefs = [.. hrefs];
        return this;
    }

    public EpubBuilder WithoutSpine()
    {
        _omitSpine = true;
        return this;
    }

    public EpubBuilder WithoutContainer()
    {
        _omitContainer = true;
        return this;
    }

    public string Build(string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        IReadOnlyList<string> spine = _spineHrefs ?? [.. _documents.Select(document => document.ManifestHref).Reverse()];
        IReadOnlyList<string> toc = _tocHrefs ?? [.. spine.Reverse()];

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        Write(zip, "mimetype", "application/epub+zip");
        if (!_omitContainer)
        {
            Write(zip, "META-INF/container.xml",
                """
                <?xml version="1.0"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
        }

        var items = new StringBuilder();
        foreach ((string _, string _, string manifestHref) in _documents)
            AppendItem(items, manifestHref, XhtmlMediaType);
        foreach ((string href, string mediaType) in _manifestOnlyRefs)
            AppendItem(items, href, mediaType);
        AppendItem(items, "toc.ncx", "application/x-dtbncx+xml");
        foreach ((string href, string mediaType) in _resources)
            AppendItem(items, href, mediaType);
        if (_cover is { } cover)
            AppendItem(items, cover.Href, cover.MediaType, cover.LegacyMeta ? null : "cover-image");
        if (_navEntries.Count > 0 || _landmarks.Count > 0)
            AppendItem(items, "nav.xhtml", XhtmlMediaType, "nav");

        var itemrefs = new StringBuilder();
        foreach (string href in spine)
            itemrefs.Append($"<itemref idref=\"{ManifestId(href)}\"{NonLinearAttribute(href)}/>");

        var opf = new StringBuilder();
        opf.Append($"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="bookid">{EscapeXml(_identifier)}</dc:identifier>
                <dc:title>{EscapeXml(_title)}</dc:title>
                <dc:language>{EscapeXml(_language)}</dc:language>{BookMetadataExtra()}
              </metadata>
              <manifest>
            """);
        opf.Append(items);
        opf.Append("  </manifest>\n");
        if (!_omitSpine)
        {
            opf.Append($"<spine toc=\"{ManifestId("toc.ncx")}\">");
            opf.Append(itemrefs);
            opf.Append("</spine>\n");
        }
        opf.Append("</package>\n");
        Write(zip, OpfHref, opf.ToString());

        var navPoints = new StringBuilder();
        int navOrder = 1;
        foreach (string href in toc)
        {
            navPoints.Append($"<navPoint id=\"nav{navOrder}\" playOrder=\"{navOrder}\"><navLabel><text>TOC entry {navOrder}</text></navLabel><content src=\"{href}\"/></navPoint>");
            navOrder++;
        }
        Write(zip, "OEBPS/toc.ncx",
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
              <head/><docTitle><text>{EscapeXml(_title)}</text></docTitle>
            """ + navPoints + "</ncx>\n");

        if (_navEntries.Count > 0 || _landmarks.Count > 0)
            Write(zip, "OEBPS/nav.xhtml", BuildNavDocument());
        foreach ((string entryName, string document, string _) in _documents)
            Write(zip, $"OEBPS/{entryName}", document);
        if (_cover is { } coverEntry)
            WriteBytes(zip, $"OEBPS/{coverEntry.Href}", coverEntry.Bytes);
        foreach ((string name, string content) in _rawEntries)
            Write(zip, name, content);
        return path;
    }

    private string BookMetadataExtra()
    {
        var extra = new StringBuilder();
        if (_author is not null)
            extra.Append("\n                <dc:creator>").Append(EscapeXml(_author)).Append("</dc:creator>");
        if (_publisher is not null)
            extra.Append("\n                <dc:publisher>").Append(EscapeXml(_publisher)).Append("</dc:publisher>");
        if (_cover is { LegacyMeta: true } legacyCover)
            extra.Append("\n                <meta name=\"cover\" content=\"").Append(ManifestId(legacyCover.Href)).Append("\"/>");
        return extra.ToString();
    }

    private string NonLinearAttribute(string href) =>
        _nonLinear.Contains(href) ? " linear=\"no\"" : "";

    private string BuildNavDocument()
    {
        var document = new StringBuilder();
        document.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        document.Append("<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\"><head><title>Navigation</title></head><body>\n");
        if (_navEntries.Count > 0)
        {
            document.Append("<nav epub:type=\"toc\"><ol>");
            foreach ((string href, string title) in _navEntries)
                document.Append("<li><a href=\"").Append(EscapeAttribute(href)).Append("\">").Append(EscapeXml(title)).Append("</a></li>");
            document.Append("</ol></nav>\n");
        }

        if (_landmarks.Count > 0)
        {
            document.Append("<nav epub:type=\"landmarks\"><ol>");
            foreach ((string type, string href, string title) in _landmarks)
                document.Append("<li><a epub:type=\"").Append(EscapeAttribute(type)).Append("\" href=\"").Append(EscapeAttribute(href)).Append("\">").Append(EscapeXml(title)).Append("</a></li>");
            document.Append("</ol></nav>\n");
        }

        document.Append("</body></html>\n");
        return document.ToString();
    }

    private const string XhtmlMediaType = "application/xhtml+xml";

    private static void AppendItem(StringBuilder items, string href, string mediaType, string? properties = null)
    {
        items.Append($"<item id=\"{ManifestId(href)}\" href=\"{href}\" media-type=\"{mediaType}\"");
        if (properties is not null)
            items.Append($" properties=\"{properties}\"");
        items.Append("/>");
    }

    private static string ManifestId(string href) =>
        "item" + new string(href.Select(character => char.IsLetterOrDigit(character) ? character : '_').ToArray());

    private static string EscapeAttribute(string text) =>
        EscapeXml(text).Replace("\"", "&quot;", StringComparison.Ordinal);

    private static string EscapeXml(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static void Write(ZipArchive zip, string name, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        // Fixed timestamps make the archive bytes reproducible regardless of when it is built.
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    private static void WriteBytes(ZipArchive zip, string name, byte[] content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using Stream stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }
}
