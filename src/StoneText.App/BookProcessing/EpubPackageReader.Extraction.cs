using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using StoneText.App.Text;

namespace StoneText.App.BookProcessing;

internal static partial class EpubPackageReader
{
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
        bool prePendingSpace = false;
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
                prePendingSpace = false;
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
                        {
                            if (UnicodeText.IsInvisible(rune))
                                continue;
                            bool separate = prePendingSpace && !Rune.IsWhiteSpace(rune);
                            prePendingSpace = false;
                            if (separate && builder.Length > 0 && builder[^1] is not (' ' or '\n')
                                && !(rune.Value <= char.MaxValue && char.IsPunctuation((char)rune.Value)))
                                builder.Append(' ');
                            builder.Append(rune);
                        }

                        break;
                    case XElement child when IsSkipped(child):
                        if (IsRawUrlAnchor(child))
                        {
                            while (builder.Length > 0 && builder[^1] == ' ')
                                builder.Length--;
                            prePendingSpace = true;
                        }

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
                if (UnicodeText.IsInvisible(rune))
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

    private static bool IsBlock(string localName) =>
        localName is "p" or "div" or "section" or "article" or "blockquote" or "ul" or "ol" or "dl"
            or "li" or "dt" or "dd" or "figure" or "figcaption" or "table" or "thead" or "tbody"
            or "tfoot" or "tr" or "header" or "footer" or "main" or "aside" or "form" or "fieldset";
}
