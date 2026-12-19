using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.BookProcessing;

[Trait("Tier", "Integration")]
public sealed class CalibreToolsTests
{
    [Fact]
    public void Resolve_finds_the_bundled_converter()
    {
        string root = WorkPaths.NewCaseDirectory("calibre-resolve");
        string executable = Path.Combine(root, "runtime", "calibre", "ebook-convert.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "fixture");

        CalibreTools tools = CalibreTools.Resolve(root);

        Assert.Equal(executable, tools.EbookConvertPath);
        Assert.Equal(executable, ApplicationFolder.Open(root).ResolveCalibre().EbookConvertPath);
    }

    [Fact]
    public void Resolve_names_the_missing_bundled_converter()
    {
        string root = WorkPaths.NewCaseDirectory("calibre-missing");
        string executable = Path.Combine(root, "runtime", "calibre", "ebook-convert.exe");

        CalibreUnavailableException failure = Assert.Throws<CalibreUnavailableException>(() =>
            CalibreTools.Resolve(root));

        Assert.Contains(executable, failure.Message);
    }

    [Fact]
    public void Import_converts_once_with_canonical_options_and_contained_environment()
    {
        const string text = "Chapter 1\n\nHello 😀.\n";
        var arranged = ArrangeFixture(text, "\tDetected chapter: Chapter 1\n");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt"), result.TextPath);
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "chapters.json"), result.ChapterIndexPath);
        Assert.Equal(text, result.Text);
        Assert.Equal(Encoding.UTF8.GetBytes(text), File.ReadAllBytes(result.TextPath));
        CalibreChapter chapter = Assert.Single(result.Chapters);
        Assert.Equal("Chapter 1", chapter.Title);
        Assert.Equal(text, chapter.Text);

        using (JsonDocument index = JsonDocument.Parse(File.ReadAllText(result.ChapterIndexPath)))
        {
            Assert.Equal(1, index.RootElement.GetProperty("schema_version").GetInt32());
            JsonElement entry = Assert.Single(index.RootElement.GetProperty("chapters").EnumerateArray());
            Assert.Equal(0, entry.GetProperty("spine_index").GetInt32());
            Assert.Equal("Chapter 1", entry.GetProperty("title").GetString());
            Assert.Equal(0, entry.GetProperty("start").GetInt32());
            Assert.Equal(text.Length, entry.GetProperty("length").GetInt32());
        }
        JsonElement capture = ReadCapture(arranged.WorkDirectory);
        Assert.Equal(new[]
        {
            arranged.InputPath,
            result.TextPath,
            "--txt-output-formatting=plain",
            "--max-line-length=0",
            "--newline=unix",
        }, capture.GetProperty("arguments").EnumerateArray().Select(value => value.GetString()).ToArray());
        JsonElement environment = capture.GetProperty("environment");
        Assert.Equal("EN", environment.GetProperty("CALIBRE_OVERRIDE_LANG").GetString());
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "config"),
            environment.GetProperty("CALIBRE_CONFIG_DIRECTORY").GetString());
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre", "temp"),
            environment.GetProperty("CALIBRE_TEMP_DIR").GetString());
        Assert.Equal(environment.GetProperty("CALIBRE_TEMP_DIR").GetString(), environment.GetProperty("TEMP").GetString());
        Assert.Equal(environment.GetProperty("CALIBRE_TEMP_DIR").GetString(), environment.GetProperty("TMP").GetString());
        Assert.Equal(Path.Combine(arranged.WorkDirectory, "calibre"), capture.GetProperty("workingDirectory").GetString());
    }

    [Fact]
    public void Import_uses_EPUB_navigation_titles_when_Calibre_detection_is_incomplete()
    {
        const string text = "1.1. Night Shift\n\nFirst body.\n\n1.2. Batty\n\nSecond body.\n\nVolume 1 Epilogue\n\nThird body.";
        var book = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "1.1. Night Shift", ["First body."])
            .AddChapterParagraphs("Text/ch02.xhtml", "1.2. Batty", ["Second body."])
            .AddChapterParagraphs("Text/ch03.xhtml", "Volume 1 Epilogue", ["Third body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml");
        var arranged = ArrangeEpubFixture(book, text, "\tDetected chapter: Volume 1 Epilogue\n");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Collection(result.Chapters,
            chapter => Assert.Equal("1.1. Night Shift", chapter.Title),
            chapter => Assert.Equal("1.2. Batty", chapter.Title),
            chapter => Assert.Equal("Volume 1 Epilogue", chapter.Title));
        Assert.Equal(text, result.Text);
    }

    [Fact]
    public void Import_skips_chapters_deleted_from_the_EPUB()
    {
        const string text = "Alpha\n\nFirst body.\n\nGamma\n\nThird body.";
        var book = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "Alpha", ["First body."])
            .AddChapterParagraphs("Text/ch02.xhtml", "Beta", ["Second body."])
            .AddChapterParagraphs("Text/ch03.xhtml", "Gamma", ["Third body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml");
        var arranged = ArrangeEpubFixture(book, text,
            "\tDetected chapter: Alpha\n\tDetected chapter: Beta\n\tDetected chapter: Gamma\n",
            ["Alpha", "Beta", "Gamma"], "OEBPS/Text/ch02.xhtml");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Collection(result.Chapters,
            chapter => Assert.Equal("Alpha", chapter.Title),
            chapter => Assert.Equal("Gamma", chapter.Title));
        Assert.Equal(text, result.Text);
    }

    [Fact]
    public void Import_skips_deleted_chapters_when_navigation_labels_differ_from_headings()
    {
        const string text = "Alpha\n\nFirst body.\n\nGamma\n\nThird body.";
        var book = EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "Alpha", ["First body."])
            .AddChapterParagraphs("Text/ch02.xhtml", "Beta", ["Second body."])
            .AddChapterParagraphs("Text/ch03.xhtml", "Gamma", ["Third body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml");
        var arranged = ArrangeEpubFixture(book, text,
            "\tDetected chapter: Alpha\n\tDetected chapter: Beta\n\tDetected chapter: Gamma\n",
            ["One", "Two", "Three"], "OEBPS/Text/ch02.xhtml");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Collection(result.Chapters,
            chapter => Assert.Equal("Alpha", chapter.Title),
            chapter => Assert.Equal("Gamma", chapter.Title));
        Assert.Equal(text, result.Text);
    }

    [Fact]
    public void Import_reads_only_english_detected_chapter_lines()
    {
        var arranged = ArrangeFixture(
            "Right\nBody.",
            "Kapitel erkannt: Wrong\nDetected chapter: Right\n");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Equal("Right", Assert.Single(result.Chapters).Title);
    }

    [Fact]
    public void Import_rejects_conversion_failure_and_deletes_partial_output()
    {
        string noise = new('x', 20_000);
        var arranged = ArrangeFixture("partial", stderr: noise, exitCode: 7);
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportException failure = Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));

        Assert.Equal(8192, failure.Diagnostics.Length);
        Assert.False(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt")));
    }

    [Fact]
    public void Import_rejects_missing_output()
    {
        var arranged = ArrangeFixture("unused", "Detected chapter: Chapter 1\n", writeOutput: false);
        var importer = new CalibreImporter(arranged.Tools);

        Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));
    }

    [Fact]
    public void Import_rejects_malformed_chapter_output_and_deletes_it()
    {
        var arranged = ArrangeFixture("Chapter 1\nBody.", "Detected chapter: Missing\n");
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportException failure = Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));

        Assert.IsType<CalibreTextException>(failure.InnerException);
        Assert.False(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt")));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x41 })]
    [InlineData(new byte[] { 0x41, 0x0D, 0x0A })]
    public void Import_rejects_non_canonical_output_bytes_and_deletes_them(byte[] outputBytes)
    {
        var arranged = ArrangeFixture("unused", "Detected chapter: A\n", outputBytes: outputBytes);
        var importer = new CalibreImporter(arranged.Tools);

        Assert.Throws<CalibreImportException>(() =>
            importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "book.txt")));
    }

    [Fact]
    public void Import_cancellation_terminates_the_converter_and_deletes_partial_output()
    {
        var arranged = ArrangeFixture("partial", sleepMilliseconds: 30_000);
        var importer = new CalibreImporter(arranged.Tools);
        string outputPath = Path.Combine(arranged.WorkDirectory, "calibre", "book.txt");
        using var cancellation = new CancellationTokenSource();
        Task run = Task.Run(() => importer.Import(arranged.InputPath, arranged.WorkDirectory, cancellation.Token));
        try
        {
            Assert.True(WaitForFile(outputPath, TimeSpan.FromSeconds(15)), "the scripted converter must create partial output");
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => run.GetAwaiter().GetResult());
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [Fact]
    public void Import_rejects_a_missing_input_before_starting_a_converter()
    {
        string root = WorkPaths.NewCaseDirectory("calibre-input-missing");
        CalibreTools tools = ScriptedCalibre.CopyTo(root);
        string workDirectory = Path.Combine(root, "work");
        var importer = new CalibreImporter(tools);

        Assert.Throws<CalibreImportException>(() =>
            importer.Import(Path.Combine(root, "missing.epub"), workDirectory, CancellationToken.None));
        Assert.False(Directory.Exists(Path.Combine(workDirectory, "calibre")));
    }

    [Fact]
    public void Import_extracts_a_well_formed_epub_directly_and_preserves_emphasis_and_scene_breaks()
    {
        var book = EpubBuilder.Book()
            .WithMetadata("Direct Title", "urn:uuid:direct-1", author: "Direct Author", language: "en", publisher: "Direct Publisher")
            .AddCover("Images/cover.png", "image/png", "direct-cover-bytes")
            .AddRawDocument("Text/ch01.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Ignored</title></head><body><h1>Chapter 1</h1><p>Before <em>silent thought.</em> After.</p><hr/><p>Final paragraph.</p></body></html>
                """)
            .AddRawDocument("Text/ch02.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Plates</title></head><body><h1>Plates</h1><p><img src="plate.png" alt="A plate"/></p></body></html>
                """)
            .AddChapterParagraphs("Text/ch03.xhtml", "Chapter 3", ["Third body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .WithNonLinear("Text/ch03.xhtml")
            .AddLandmark("bodymatter", "Text/ch01.xhtml", "Start");
        var arranged = ArrangeEpubFixture(book, "GARBAGE FROM CALIBRE", "Detected chapter: Garbage\n",
            ["TOC One", "TOC Two", "TOC Three"]);
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        const string firstText = "Chapter 1\n\nBefore *silent thought.* After.\n\n***\n\nFinal paragraph.";
        const string thirdText = "Chapter 3\n\nThird body.";
        Assert.Equal(firstText + "\n\n" + thirdText, result.Text);
        Assert.Equal(result.Text, File.ReadAllText(result.TextPath));
        Assert.Collection(result.Chapters,
            first =>
            {
                Assert.Equal("Chapter 1", first.Title);
                Assert.Equal(firstText, first.Text);
                Assert.True(first.Linear);
                Assert.Equal(["bodymatter"], first.LandmarkTypes);
            },
            third =>
            {
                Assert.Equal("Chapter 3", third.Title);
                Assert.False(third.Linear);
            });
        Assert.Equal("Direct Title", result.BookTitle);
        Assert.Equal("Direct Author", result.Author);
        Assert.Equal("en", result.Language);
        Assert.Equal("Direct Publisher", result.Publisher);
        Assert.Equal("image/png", result.CoverMediaType);
        Assert.Equal("OEBPS/Images/cover.png", result.CoverImagePath);
        Assert.Equal(Encoding.UTF8.GetBytes("direct-cover-bytes"), result.CoverBytes);
        Assert.False(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "capture.json")),
            "direct extraction must not run the converter");
    }

    [Fact]
    public void Import_falls_back_to_calibre_when_a_spine_document_is_malformed()
    {
        var book = EpubBuilder.Book()
            .AddRawDocument("Text/ch01.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Broken</title></head><body><h1>Chapter 1</h1><p>Unclosed paragraph.</body></html>
                """)
            .AddChapterParagraphs("Text/ch02.xhtml", "Chapter 2", ["Second body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml");
        var arranged = ArrangeEpubFixture(book, "Chapter 1\n\nFallback body.\n\nChapter 2\n\nSecond body.",
            "\tDetected chapter: Chapter 1\n\tDetected chapter: Chapter 2\n",
            ["Chapter 1", "Chapter 2"]);
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.Equal(["Chapter 1", "Chapter 2"], result.Chapters.Select(chapter => chapter.Title!).ToArray());
        Assert.Contains("Fallback body.", result.Text, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "capture.json")),
            "the converter is the fallback for a malformed EPUB");
    }

    [Fact]
    public void Import_fallback_to_calibre_carries_spine_linearity_and_landmarks()
    {
        var book = EpubBuilder.Book()
            .AddRawDocument("Text/ch01.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Broken</title></head><body><h1>Chapter 1</h1><p>Unclosed paragraph.</body></html>
                """)
            .AddChapterParagraphs("Text/ch02.xhtml", "Chapter 2", ["Second body."])
            .AddChapterParagraphs("Text/ch03.xhtml", "Chapter 3", ["Third body."])
            .SetSpineOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .SetTocOrder("Text/ch01.xhtml", "Text/ch02.xhtml", "Text/ch03.xhtml")
            .WithNonLinear("Text/ch02.xhtml")
            .AddLandmark("bodymatter", "Text/ch01.xhtml", "Start")
            .AddLandmark("toc", "Text/ch02.xhtml", "Contents");
        var arranged = ArrangeEpubFixture(book,
            "Chapter 1\n\nFirst body.\n\nChapter 2\n\nSecond body.\n\nChapter 3\n\nThird body.",
            "\tDetected chapter: Chapter 1\n\tDetected chapter: Chapter 2\n\tDetected chapter: Chapter 3\n",
            ["Chapter 1", "Chapter 2", "Chapter 3"]);
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "capture.json")),
            "the converter is the fallback for a malformed EPUB");
        Assert.Collection(result.Chapters,
            first =>
            {
                Assert.Equal("Chapter 1", first.Title);
                Assert.True(first.Linear);
                Assert.Equal(["bodymatter"], first.LandmarkTypes);
            },
            second =>
            {
                Assert.Equal("Chapter 2", second.Title);
                Assert.False(second.Linear);
                Assert.Equal(["toc"], second.LandmarkTypes);
            },
            third =>
            {
                Assert.Equal("Chapter 3", third.Title);
                Assert.True(third.Linear);
                Assert.Null(third.LandmarkTypes);
            });
    }

    [Fact]
    public void Import_fallback_skipped_illustration_chapter_does_not_shift_spine_enrichment()
    {
        var book = EpubBuilder.Book()
            .AddChapterParagraphs("Text/illus.xhtml", "Illustration", ["A plate."])
            .AddRawDocument("Text/ch01.xhtml",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Broken</title></head><body><h1>Chapter 1</h1><p>Unclosed paragraph.</body></html>
                """)
            .AddChapterParagraphs("Text/ch02.xhtml", "Chapter 2", ["Second body."])
            .SetSpineOrder("Text/illus.xhtml", "Text/ch01.xhtml", "Text/ch02.xhtml")
            .SetTocOrder("Text/illus.xhtml", "Text/ch01.xhtml", "Text/ch02.xhtml")
            .WithNonLinear("Text/illus.xhtml")
            .AddLandmark("bodymatter", "Text/illus.xhtml", "Start")
            .AddLandmark("toc", "Text/ch01.xhtml", "Contents");
        var arranged = ArrangeEpubFixture(book,
            "Chapter 1\n\nFirst body.\n\nChapter 2\n\nSecond body.",
            "\tDetected chapter: Chapter 1\n\tDetected chapter: Chapter 2\n",
            ["Cover", "Chapter One", "Chapter Two"]);
        var importer = new CalibreImporter(arranged.Tools);

        CalibreImportResult result = importer.Import(arranged.InputPath, arranged.WorkDirectory, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(arranged.WorkDirectory, "calibre", "capture.json")),
            "the converter is the fallback for a malformed EPUB");
        Assert.Collection(result.Chapters,
            first =>
            {
                Assert.Equal("Chapter 1", first.Title);
                Assert.True(first.Linear);
                Assert.Null(first.LandmarkTypes);
            },
            second =>
            {
                Assert.Equal("Chapter 2", second.Title);
                Assert.True(second.Linear);
                Assert.Null(second.LandmarkTypes);
            });
    }

    private static (CalibreTools Tools, string InputPath, string WorkDirectory) ArrangeEpubFixture(
        EpubBuilder book,
        string output,
        string stdout,
        IReadOnlyList<string>? tocTitles = null,
        string? deletedEntry = null)
    {
        string root = WorkPaths.NewCaseDirectory("calibre-epub");
        CalibreTools tools = ScriptedCalibre.CopyTo(root);
        string inputPath = book.Build(root, "book.epub");
        SetTocTitles(inputPath, tocTitles ?? ["1.1. Night Shift", "1.2. Batty", "Volume 1 Epilogue"]);
        if (deletedEntry is not null)
        {
            using ZipArchive archive = ZipFile.Open(inputPath, ZipArchiveMode.Update);
            archive.GetEntry(deletedEntry)!.Delete();
        }
        string workDirectory = Path.Combine(root, "work");
        Directory.CreateDirectory(workDirectory);
        var request = new Dictionary<string, object?>
        {
            ["output"] = output,
            ["stdout"] = stdout,
            ["stderr"] = "",
            ["exitCode"] = 0,
            ["sleepMilliseconds"] = 0,
            ["writeOutput"] = true,
        };
        using (ZipArchive archive = ZipFile.Open(inputPath, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(archive.CreateEntry("request.json").Open(), new UTF8Encoding(false)))
        {
            writer.Write(JsonSerializer.Serialize(request));
        }
        return (tools, inputPath, workDirectory);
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
        if (points.Length != titles.Count)
            throw new InvalidOperationException("The fixture TOC and title count differ.");
        for (int index = 0; index < points.Length; index++)
            points[index].Element(ns + "navLabel")!.Element(ns + "text")!.Value = titles[index];
        entry.Delete();
        using var writer = new StreamWriter(archive.CreateEntry("OEBPS/toc.ncx").Open(), new UTF8Encoding(false));
        writer.Write(document.ToString());
    }

    private static (CalibreTools Tools, string InputPath, string WorkDirectory) ArrangeFixture(
        string output,
        string stdout = "",
        string stderr = "",
        int exitCode = 0,
        int sleepMilliseconds = 0,
        byte[]? outputBytes = null,
        bool writeOutput = true)
    {
        string root = WorkPaths.NewCaseDirectory("calibre-convert");
        CalibreTools tools = ScriptedCalibre.CopyTo(root);
        string inputPath = Path.Combine(root, "book.epub");
        string workDirectory = Path.Combine(root, "work area");
        Directory.CreateDirectory(workDirectory);
        var request = new Dictionary<string, object?>
        {
            ["output"] = output,
            ["stdout"] = stdout,
            ["stderr"] = stderr,
            ["exitCode"] = exitCode,
            ["sleepMilliseconds"] = sleepMilliseconds,
            ["writeOutput"] = writeOutput,
        };
        if (outputBytes is not null)
            request["outputBytesBase64"] = Convert.ToBase64String(outputBytes);
        File.WriteAllText(inputPath, JsonSerializer.Serialize(request), new UTF8Encoding(false));
        return (tools, inputPath, workDirectory);
    }

    private static JsonElement ReadCapture(string workDirectory)
    {
        string path = Path.Combine(workDirectory, "calibre", "capture.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }

    private static bool WaitForFile(string path, TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < timeout)
        {
            if (File.Exists(path))
                return true;
            Thread.Sleep(10);
        }
        return File.Exists(path);
    }

    private static class ScriptedCalibre
    {
        private static readonly object Gate = new();
        private static string? _builtDirectory;

        public static CalibreTools CopyTo(string root)
        {
            lock (Gate)
            {
                EnsureBuilt();
                string destination = Path.Combine(root, "runtime", "calibre");
                Directory.CreateDirectory(destination);
                foreach (string source in Directory.GetFiles(_builtDirectory!))
                    File.Copy(source, Path.Combine(destination, Path.GetFileName(source)), overwrite: true);
                return CalibreTools.Resolve(root);
            }
        }

        private static void EnsureBuilt()
        {
            if (_builtDirectory is not null)
                return;
            string projectDirectory = Path.Combine(WorkPaths.ChildBuildRoot, "calibre-fixture");
            string projectPath = Path.Combine(projectDirectory, "CalibreFixture.csproj");
            WriteIfChanged(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>ebook-convert</AssemblyName>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """);
            WriteIfChanged(Path.Combine(projectDirectory, "Directory.Build.props"), """
                <Project>
                  <PropertyGroup>
                    <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)obj/</BaseIntermediateOutputPath>
                    <MSBuildProjectExtensionsPath>$(BaseIntermediateOutputPath)</MSBuildProjectExtensionsPath>
                    <BaseOutputPath>$(MSBuildThisFileDirectory)bin/</BaseOutputPath>
                  </PropertyGroup>
                </Project>
                """);
            WriteIfChanged(Path.Combine(projectDirectory, "Program.cs"), """
                using System.IO.Compression;
                using System.Text;
                using System.Text.Json;

                string[] arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
                string config = Environment.GetEnvironmentVariable("CALIBRE_CONFIG_DIRECTORY")!;
                string temp = Environment.GetEnvironmentVariable("CALIBRE_TEMP_DIR")!;
                Directory.CreateDirectory(config);
                Directory.CreateDirectory(temp);
                var capture = new Dictionary<string, object?>
                {
                    ["arguments"] = arguments,
                    ["workingDirectory"] = Environment.CurrentDirectory,
                    ["environment"] = new Dictionary<string, string?>
                    {
                        ["CALIBRE_OVERRIDE_LANG"] = Environment.GetEnvironmentVariable("CALIBRE_OVERRIDE_LANG"),
                        ["CALIBRE_CONFIG_DIRECTORY"] = config,
                        ["CALIBRE_TEMP_DIR"] = temp,
                        ["TEMP"] = Environment.GetEnvironmentVariable("TEMP"),
                        ["TMP"] = Environment.GetEnvironmentVariable("TMP"),
                    },
                };
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(config)!, "capture.json"),
                    JsonSerializer.Serialize(capture), new UTF8Encoding(false));

                using JsonDocument request = ReadRequest(arguments[0]);
                JsonElement root = request.RootElement;
                if (root.GetProperty("writeOutput").GetBoolean())
                {
                    if (root.TryGetProperty("outputBytesBase64", out JsonElement bytes))
                        File.WriteAllBytes(arguments[1], Convert.FromBase64String(bytes.GetString()!));
                    else
                        File.WriteAllText(arguments[1], root.GetProperty("output").GetString()!, new UTF8Encoding(false));
                }
                Console.Write(root.GetProperty("stdout").GetString());
                Console.Error.Write(root.GetProperty("stderr").GetString());
                Thread.Sleep(root.GetProperty("sleepMilliseconds").GetInt32());
                return root.GetProperty("exitCode").GetInt32();

                static JsonDocument ReadRequest(string path)
                {
                    using FileStream input = File.OpenRead(path);
                    byte[] signature = new byte[4];
                    input.ReadExactly(signature);
                    if (signature[0] != 0x50 || signature[1] != 0x4B || signature[2] != 0x03 || signature[3] != 0x04)
                        return JsonDocument.Parse(File.ReadAllText(path));
                    using ZipArchive archive = ZipFile.OpenRead(path);
                    using Stream stream = archive.GetEntry("request.json")!.Open();
                    return JsonDocument.Parse(stream);
                }
                """);

            var start = new ProcessStartInfo
            {
                FileName = HostPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(projectPath);
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("Debug");
            start.ArgumentList.Add("--nologo");
            string buildTemp = WorkPaths.ChildBuildRoot;
            Directory.CreateDirectory(buildTemp);
            start.EnvironmentVariables["TEMP"] = buildTemp;
            start.EnvironmentVariables["TMP"] = buildTemp;
            start.EnvironmentVariables["NUGET_PACKAGES"] = Path.Combine(WorkPaths.CacheRoot, "nuget");
            start.EnvironmentVariables["DOTNET_CLI_HOME"] = Path.Combine(WorkPaths.CacheRoot, "dotnet-home");
            start.EnvironmentVariables["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            start.EnvironmentVariables["DOTNET_NOLOGO"] = "1";

            using var build = Process.Start(start)!;
            Task<string> stdout = build.StandardOutput.ReadToEndAsync();
            Task<string> stderr = build.StandardError.ReadToEndAsync();
            if (!build.WaitForExit(300_000))
            {
                try { build.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new InvalidOperationException("The scripted Calibre fixture build exceeded its deadline.");
            }
            string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
            if (build.ExitCode != 0)
                throw new InvalidOperationException($"The scripted Calibre fixture build failed:\n{output}");
            _builtDirectory = Path.GetDirectoryName(Directory.GetFiles(
                Path.Combine(projectDirectory, "bin"), "ebook-convert.exe", SearchOption.AllDirectories).Single())!;
        }

        private static string HostPath
        {
            get
            {
                string processPath = Environment.ProcessPath ?? string.Empty;
                if (Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                    return processPath;
                string? dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
                if (dotnetRoot is not null && File.Exists(Path.Combine(dotnetRoot, "dotnet.exe")))
                    return Path.Combine(dotnetRoot, "dotnet.exe");
                return "dotnet";
            }
        }

        private static void WriteIfChanged(string path, string content)
        {
            if (File.Exists(path) && File.ReadAllText(path) == content)
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }
    }
}
