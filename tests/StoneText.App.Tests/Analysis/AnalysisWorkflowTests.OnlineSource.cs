using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Persistence;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Analysis;

public sealed partial class AnalysisWorkflowTests
{
    private static string OnlineBook(string caseDirectory, string fileName, string[] paragraphs)
    {
        return EpubBuilder.Book()
            .AddChapterParagraphs("Text/ch01.xhtml", "One", paragraphs)
            .SetSpineOrder("Text/ch01.xhtml")
            .Build(caseDirectory, fileName);
    }

    private static string OnlineBookEpub(string caseDirectory)
    {
        return OnlineBook(
            caseDirectory,
            "online.epub",
            [
                "\"Hello Bob,\" said Alice.",
                "\"Hi Alice,\" said Bob.",
                "\"Morning,\" said Bob.",
                "The wind moved through the trees.",
            ]);
    }

    private static void WriteOnlineEnv(string appDirectory)
    {
        Directory.CreateDirectory(appDirectory);
        File.WriteAllText(
            Path.Combine(appDirectory, ".env"),
            """{"name":"primary","type":"openai","url":"https://llm.example.com/v1","key":"secret","model":"model-x","max_input_tokens":16000,"max_output_tokens":8000}""" + "\n");
    }

    private static OnlineComposition ComposeOnline(
        string caseDirectory,
        string epub,
        string appDirectory,
        OnlineChatHandler handler,
        AppConfig? config = null,
        Func<int?>? entryCount = null)
    {
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot);
        workflow.Import(epub);
        AppConfig effective = config ?? TestSettings.Config(appDirectory);
        var document = new ConfigDocument(effective, appDirectory);
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(dataRoot),
            new ScriptedPreviewPlayer(),
            document,
            llmEntryCount: entryCount ?? (() => 1),
            createOnlineRunner: () => new OnlineAnalysisRunner(
                (cap, directory) => new OnlineWireClient(
                    new HttpClient(handler),
                    OnlineEntry.Load(directory),
                    cap,
                    directory)))
        {
            PickEpubPath = () => epub,
        };
        model.SelectedAttributionSource = AttributionSource.Online;
        return new OnlineComposition(model, workflow, handler, appDirectory, document);
    }

    private static OnlineComposition ComposeOnlineBook(
        string caseDirectory,
        Func<IReadOnlyList<OnlinePromptLine>, string> respond)
    {
        string epub = OnlineBookEpub(caseDirectory);
        string appDirectory = WorkPaths.NewCaseDirectory("analysis-online-app");
        WriteOnlineEnv(appDirectory);
        var handler = new OnlineChatHandler(respond);
        return ComposeOnline(caseDirectory, epub, appDirectory, handler);
    }

    private static readonly Regex KeyedLine =
        new(@"^\[([0-9a-z]+)\] (.*)$", RegexOptions.CultureInvariant);

    private static OnlinePromptLine[] OnlinePromptLines(string user)
    {
        const string startTag = "<lines>\n";
        int start = user.IndexOf(startTag, StringComparison.Ordinal) + startTag.Length;
        int end = user.IndexOf("\n</lines>", start, StringComparison.Ordinal);
        return user[start..end]
            .Split('\n')
            .Select(line =>
            {
                Match match = KeyedLine.Match(line);
                return match.Success
                    ? new OnlinePromptLine(match.Groups[1].Value, match.Groups[2].Value)
                    : new OnlinePromptLine(null, line);
            })
            .ToArray();
    }

    private static string OnlineKeyFor(IReadOnlyList<OnlinePromptLine> lines, string text) =>
        Assert.Single(lines, line => line.Text == text).Key
        ?? throw new InvalidOperationException("The sentence was not keyed: " + text);

    private static string StageOneReply(
        IReadOnlyList<(string Id, string Name, string Gender)> speakers,
        params (string Key, string Code)[] assignments) =>
        JsonSerializer.Serialize(new
        {
            reasoning = (string?)null,
            speakers = speakers.Select(speaker => new
            {
                id = speaker.Id,
                name = speaker.Name,
                aliases = Array.Empty<string>(),
                gender = speaker.Gender,
                viewpoint = false,
            }),
            assignments = assignments.ToDictionary(entry => entry.Key, entry => entry.Code),
        });

    private static string[] SpanTexts(string text, IEnumerable<SourceSpan> spans) =>
        spans.Select(span => text.Substring(span.CharStart, span.CharEnd - span.CharStart)).ToArray();

    private sealed record OnlinePromptLine(string? Key, string Text);

    private sealed record OnlineComposition(
        MainWindowViewModel ViewModel,
        BookWorkflow Workflow,
        OnlineChatHandler Handler,
        string AppDirectory,
        ConfigDocument Document);

    private sealed class OnlineChatHandler(
        Func<IReadOnlyList<OnlinePromptLine>, string> respond) : HttpMessageHandler
    {
        internal List<string> UserPrompts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body);
            string[] messages = document.RootElement
                .GetProperty("messages")
                .EnumerateArray()
                .Select(message => message.GetProperty("content").GetString() ?? "")
                .ToArray();
            string user = messages[^1];
            UserPrompts.Add(user);
            string content = respond(OnlinePromptLines(user));
            string payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task Online_failure_surfaces_entry_and_block_names_on_the_book_line()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-failure");
        string epub = OnlineBookEpub(caseDirectory);
        string appDirectory = WorkPaths.NewCaseDirectory("analysis-online-failure-app");
        WriteOnlineEnv(appDirectory);
        var failures = new FailingOnlineHandler();
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        var workflow = BookWorkflowFixture.Open(dataRoot);
        workflow.Import(epub);
        var model = new MainWindowViewModel(
            workflow,
            TtsProviderRegistry.Empty,
            action => action(),
            TestSettings.For(dataRoot),
            new ScriptedPreviewPlayer(),
            new ConfigDocument(TestSettings.Config(appDirectory), appDirectory),
            llmEntryCount: () => 1,
            createOnlineRunner: () => new OnlineAnalysisRunner(
                (cap, directory) => new OnlineWireClient(
                    new HttpClient(failures),
                    OnlineEntry.Load(directory),
                    cap,
                    directory)))
        {
            PickEpubPath = () => epub,
        };
        model.SelectedAttributionSource = AttributionSource.Online;

        await model.AnalyzeAsync();

        Assert.Contains("primary", model.BookFailureText, StringComparison.Ordinal);
        Assert.Contains("stage1/block-0", model.BookFailureText, StringComparison.Ordinal);
        Assert.Empty(model.ReviewRows);
        Assert.Null(workflow.ReadSnapshot().Analysis);
    }

    [Fact]
    public async Task Online_with_zero_entries_refuses_naming_the_env_file()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-zero");
        string epub = OnlineBookEpub(caseDirectory);
        string appDirectory = WorkPaths.NewCaseDirectory("analysis-online-zero-app");
        Directory.CreateDirectory(appDirectory);
        OnlineComposition online = ComposeOnline(
            caseDirectory,
            epub,
            appDirectory,
            new OnlineChatHandler(_ => throw new InvalidOperationException("No request is sent without an entry.")));

        await online.ViewModel.AnalyzeAsync();

        Assert.Contains(".env", online.ViewModel.BookFailureText, StringComparison.Ordinal);
        Assert.Empty(online.ViewModel.ReviewRows);
        Assert.Null(online.Workflow.ReadSnapshot().Analysis);
    }

    [Fact]
    public async Task Online_unkeyed_narration_stays_out_of_unknown_spans()
    {
        const string aliceLine = "\"Hello Bob,\" said Alice.";
        const string bobReply = "\"Hi Alice,\" said Bob.";
        const string bobMorning = "\"Morning,\" said Bob.";
        const string narration = "The wind moved through the trees.";
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-narration");
        OnlineComposition online = ComposeOnlineBook(
            caseDirectory,
            lines => StageOneReply(
                [("S1", "Alice", "female"), ("S2", "Bob", "male")],
                (OnlineKeyFor(lines, aliceLine), "S1"),
                (OnlineKeyFor(lines, bobReply), "S2"),
                (OnlineKeyFor(lines, bobMorning), "S2")));

        await online.ViewModel.AnalyzeAsync();

        Assert.True(string.IsNullOrEmpty(online.ViewModel.BookFailureText), online.ViewModel.BookFailureText);
        Assert.Single(online.Handler.UserPrompts);
        AnalysisResult result = online.Workflow.ReadSnapshot().Analysis!;
        Chapter chapter = Assert.Single(online.Workflow.ReadSnapshot().Import!.IncludedChapters);
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        Assert.Equal(1, alice.PassageCount);
        Assert.Equal([aliceLine], SpanTexts(chapter.Text, alice.Spans));
        Assert.Equal(2, bob.PassageCount);
        Assert.Equal([bobReply, bobMorning], SpanTexts(chapter.Text, bob.Spans));
        Assert.Empty(result.UnknownSpans);
        Assert.DoesNotContain(narration, SpanTexts(chapter.Text, result.UnknownSpans));
    }

    private sealed class FailingOnlineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        }
    }
}
