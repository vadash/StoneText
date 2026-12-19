using System.Text;
using StoneText.App.Audio;

namespace StoneText.App.BookProcessing;

internal sealed record CalibreTools(string EbookConvertPath)
{
    public const string RelativeDirectory = "runtime/calibre";
    public const string ExecutableName = "ebook-convert.exe";

    public static CalibreTools Resolve(string appDirectory)
    {
        ArgumentNullException.ThrowIfNull(appDirectory);
        string executable = Path.Combine(
            appDirectory, RelativeDirectory.Replace('/', Path.DirectorySeparatorChar), ExecutableName);
        if (!File.Exists(executable))
            throw new CalibreUnavailableException(
                $"The bundled Calibre converter is missing: {executable}. Reinstall the application folder with its runtime/calibre tree.");
        return new CalibreTools(executable);
    }
}

internal sealed class CalibreUnavailableException(string message) : Exception(message);

/// <summary>One bounded bundled-Calibre conversion per import, confined to the supplied work area.</summary>
internal sealed class CalibreImporter(CalibreTools tools) : ICalibreImporter
{
    private const int MaxDiagnosticCharacters = 8192;
    private const string DetectedChapterPrefix = "Detected chapter: ";
    private static readonly TimeSpan ConversionDeadline = TimeSpan.FromMinutes(10);

    public CalibreImportResult Import(
        string epubPath,
        string workDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(epubPath);
        ArgumentNullException.ThrowIfNull(workDirectory);
        if (!File.Exists(epubPath))
            throw new CalibreImportException($"EPUB file not found: {epubPath}");
        cancellationToken.ThrowIfCancellationRequested();

        EpubPackage package = EpubPackageReader.Read(epubPath);
        string conversionRoot = Path.Combine(Path.GetFullPath(workDirectory), "calibre");
        string outputPath = Path.Combine(conversionRoot, "book.txt");
        string indexPath = Path.Combine(conversionRoot, "chapters.json");
        string diagnostics = "";
        try
        {
            string configDirectory = Path.Combine(conversionRoot, "config");
            string tempDirectory = Path.Combine(conversionRoot, "temp");
            Directory.CreateDirectory(configDirectory);
            Directory.CreateDirectory(tempDirectory);
            File.Delete(outputPath);
            File.Delete(indexPath);

            if (package.Chapters.Count > 0)
            {
                var directChapters = new List<CalibreChapter>(package.Chapters.Count);
                var directText = new StringBuilder();
                foreach (EpubExtractedChapter extracted in package.Chapters)
                {
                    if (directText.Length > 0)
                        directText.Append("\n\n");
                    int start = directText.Length;
                    directText.Append(extracted.Text);
                    directChapters.Add(new CalibreChapter(
                        directChapters.Count,
                        start,
                        extracted.Text,
                        extracted.Title,
                        extracted.Linear,
                        extracted.LandmarkTypes));
                }

                string joinedText = directText.ToString();
                File.WriteAllText(outputPath, joinedText, new UTF8Encoding(false));
                CalibreChapterIndex.Write(indexPath, directChapters);
                return WithPackageMetadata(
                    new CalibreImportResult(outputPath, joinedText, directChapters) { ChapterIndexPath = indexPath },
                    package);
            }

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["CALIBRE_OVERRIDE_LANG"] = "EN",
                ["CALIBRE_CONFIG_DIRECTORY"] = configDirectory,
                ["CALIBRE_TEMP_DIR"] = tempDirectory,
                ["TEMP"] = tempDirectory,
                ["TMP"] = tempDirectory,
            };
            string[] arguments =
            [
                Path.GetFullPath(epubPath),
                outputPath,
                "--txt-output-formatting=plain",
                "--max-line-length=0",
                "--newline=unix",
            ];
            using var process = new ToolProcess();
            ToolRunResult result = process.Run(
                tools.EbookConvertPath, arguments, conversionRoot, ConversionDeadline, environment, cancellationToken);
            diagnostics = BoundedDiagnostics(result.StandardOutput, result.StandardError);
            if (result.ExitCode != 0)
                throw new CalibreImportException(
                    $"Calibre conversion failed with exit code {result.ExitCode}.", diagnostics);
            if (!File.Exists(outputPath))
                throw new CalibreImportException("Calibre conversion produced no TXT output.", diagnostics);

            string text = ReadCanonicalText(outputPath);
            List<string> titles = DetectedChapterTitles(result.StandardOutput);
            IReadOnlyList<CalibreChapter> chapters = ParseChapters(text, package, titles);
            CalibreChapterIndex.Write(indexPath, chapters);
            return WithPackageMetadata(
                new CalibreImportResult(outputPath, text, chapters) { ChapterIndexPath = indexPath },
                package);
        }
        catch (OperationCanceledException)
        {
            DeletePartialOutput(outputPath, indexPath);
            throw;
        }
        catch (CalibreImportException)
        {
            DeletePartialOutput(outputPath, indexPath);
            throw;
        }
        catch (CalibreTextException failure)
        {
            DeletePartialOutput(outputPath, indexPath);
            throw new CalibreImportException("Calibre produced malformed chapter output.", diagnostics, failure);
        }
        catch (DecoderFallbackException failure)
        {
            DeletePartialOutput(outputPath, indexPath);
            throw new CalibreImportException("Calibre TXT output is not valid UTF-8.", diagnostics, failure);
        }
        catch (OpusEncodingException failure)
        {
            DeletePartialOutput(outputPath, indexPath);
            throw new CalibreImportException("Calibre conversion could not complete.", diagnostics, failure);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            DeletePartialOutput(outputPath, indexPath);
            throw new CalibreImportException("Calibre conversion could not access its work area.", diagnostics, failure);
        }
    }

    private static string ReadCanonicalText(string path) =>
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
            .GetString(File.ReadAllBytes(path));

    private static CalibreImportResult WithPackageMetadata(CalibreImportResult result, EpubPackage package) =>
        result with
        {
            BookTitle = package.Title,
            Author = package.Author,
            Language = package.Language,
            Publisher = package.Publisher,
            CoverBytes = package.Cover?.Bytes,
            CoverMediaType = package.Cover?.MediaType,
            CoverImagePath = package.Cover?.Href,
        };

    private static IReadOnlyList<CalibreChapter> ParseChapters(
        string text,
        EpubPackage package,
        IReadOnlyList<string> detectedTitles)
    {
        string[] navigationTitles = package.TocEntries.Select(entry => entry.Title).ToArray();
        if (navigationTitles.Length > 0)
        {
            try
            {
                return EnrichChapters(CalibreText.Parse(text, navigationTitles), package);
            }
            catch (CalibreTextException)
            {
                // Navigation labels need not match visible headings. Keep Calibre's detection as fallback.
            }
            if (TryParsePresent(text, navigationTitles) is { } chapters)
                return EnrichChapters(chapters, package);
        }
        if (TryParsePresent(text, detectedTitles) is { } detected)
            return EnrichChapters(detected, package);
        return EnrichChapters(CalibreText.Parse(text, detectedTitles), package);
    }

    private static IReadOnlyList<CalibreChapter> EnrichChapters(
        IReadOnlyList<CalibreChapter> chapters,
        EpubPackage package)
    {
        if (package.Spine.Count == 0 && package.Landmarks.Count == 0)
            return chapters;
        var spineByHref = new Dictionary<string, EpubSpineItem>(StringComparer.Ordinal);
        foreach (EpubSpineItem item in package.Spine)
            spineByHref.TryAdd(item.Href, item);
        var landmarksByHref = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (EpubLandmark landmark in package.Landmarks)
        {
            if (!landmarksByHref.TryGetValue(landmark.Href, out List<string>? types))
                landmarksByHref[landmark.Href] = types = [];
            if (!types.Contains(landmark.Type))
                types.Add(landmark.Type);
        }

        var tocByTitle = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
        foreach (EpubTocEntry entry in package.TocEntries)
        {
            if (!tocByTitle.TryGetValue(entry.Title, out Queue<string>? hrefs))
                tocByTitle[entry.Title] = hrefs = new Queue<string>();
            hrefs.Enqueue(entry.Href);
        }

        var enriched = new List<CalibreChapter>(chapters.Count);
        for (int index = 0; index < chapters.Count; index++)
        {
            CalibreChapter chapter = chapters[index];
            string? href = null;
            if (chapter.Title is not null
                && tocByTitle.TryGetValue(chapter.Title, out Queue<string>? tocHrefs)
                && tocHrefs.Count > 0)
                href = tocHrefs.Dequeue();
            else if (index < package.Spine.Count)
                href = package.Spine[index].Href;
            if (href is null)
            {
                enriched.Add(chapter);
                continue;
            }

            bool linear = !spineByHref.TryGetValue(href, out EpubSpineItem? spineItem) || spineItem.Linear;
            IReadOnlyList<string>? landmarkTypes = landmarksByHref.TryGetValue(href, out List<string>? types)
                ? types
                : null;
            enriched.Add(chapter with { Linear = linear, LandmarkTypes = landmarkTypes });
        }

        return enriched;
    }

    /// <summary>Retries a stale title list without the titles absent from the converted text.
    /// Deleted documents leave stale navigation and detection entries behind; a title with no
    /// standalone line cannot be a split point. Missing-retry order and duplicate semantics stay strict.</summary>
    private static IReadOnlyList<CalibreChapter>? TryParsePresent(string text, IReadOnlyList<string> titles)
    {
        if (titles.Count == 0)
            return null;
        var lines = new HashSet<string>(StringComparer.Ordinal);
        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            lines.Add(text[lineStart..lineEnd]);
            if (newline < 0)
                break;
            lineStart = newline + 1;
        }
        string[] present = titles.Where(lines.Contains).ToArray();
        if (present.Length == 0 || present.SequenceEqual(titles))
            return null;
        try
        {
            return CalibreText.Parse(text, present);
        }
        catch (CalibreTextException)
        {
            return null;
        }
    }

    private static List<string> DetectedChapterTitles(string output)
    {
        var titles = new List<string>();
        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.Length > 0 && rawLine[^1] == '\r' ? rawLine[..^1] : rawLine;
            line = line.TrimStart();
            if (line.StartsWith(DetectedChapterPrefix, StringComparison.Ordinal))
                titles.Add(line[DetectedChapterPrefix.Length..]);
        }
        return titles;
    }

    private static string BoundedDiagnostics(string standardOutput, string standardError)
    {
        string combined = string.IsNullOrEmpty(standardError)
            ? standardOutput
            : standardOutput + "\n--- stderr ---\n" + standardError;
        return combined.Length > MaxDiagnosticCharacters
            ? combined[^MaxDiagnosticCharacters..]
            : combined;
    }

    private static void DeletePartialOutput(params string[] paths)
    {
        try
        {
            foreach (string path in paths)
                File.Delete(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Preserve the conversion or cancellation failure when a locked partial file cannot be removed.
        }
    }
}

internal sealed class CalibreImportException(
    string message,
    string diagnostics = "",
    Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Diagnostics { get; } = diagnostics;
}
