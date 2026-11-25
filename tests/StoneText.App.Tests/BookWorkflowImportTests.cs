using StoneText.App.BookProcessing;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests;

/// <summary>
/// Behavioral tests for the application-facing BookWorkflow seam: import, chapter inclusion, safe
/// naming, and visible failures, asserted through user-visible outcomes on real files. Each part
/// covers one family of those outcomes and shares the helpers below.
/// </summary>
public sealed partial class BookWorkflowImportTests
{
    private static async Task<(BookWorkflow Workflow, MainWindowViewModel Model, ImportResult Result)> ImportAsync(
        int chapterCount, string label)
    {
        string caseDirectory = WorkPaths.NewCaseDirectory(label);
        string dataRoot = CreateDataRoot(caseDirectory);
        var chapters = new List<CalibreChapter>();
        int start = 0;
        for (int index = 1; index <= chapterCount; index++)
        {
            string text = $"Chapter {index}\nBody {index}.";
            chapters.Add(new(index - 1, start, text, $"Chapter {index}"));
            start += text.Length + 2;
        }
        var scriptedBook = new ScriptedCalibreBook(
            string.Join("\n\n", chapters.Select(chapter => chapter.Text)), chapters);
        string epub = EpubBuilder.Book().AddChapter("Text/source.xhtml", "Source body")
            .Build(caseDirectory, "book.epub");
        var workflow = BookWorkflowFixture.Open(dataRoot, importerFactory: () => new ScriptedCalibreImporter(scriptedBook));
        var model = new MainWindowViewModel(workflow, TtsProviderRegistry.Empty, action => action(), TestSettings.For(workflow.DataRoot), new ScriptedPreviewPlayer(), TestSettings.Document(workflow.DataRoot)) { PickEpubPath = () => epub };
        await model.ImportAsync();
        return (workflow, model, workflow.ReadSnapshot().Import!);
    }

    private static string CreateDataRoot(string caseDirectory)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        return dataRoot;
    }

    private static string Repeat(string text, int count)
    {
        var builder = new System.Text.StringBuilder(text.Length * count);
        for (int index = 0; index < count; index++)
            builder.Append(text);
        return builder.ToString();
    }

    private static byte[] Sha256(string path) =>
        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
}
