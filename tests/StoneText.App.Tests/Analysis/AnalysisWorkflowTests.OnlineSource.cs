using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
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
        string extract,
        string merge,
        Func<string, string> assign,
        Func<string, string>? qa = null,
        int sendDelayMilliseconds = 0)
    {
        string epub = OnlineBookEpub(caseDirectory);
        string appDirectory = WorkPaths.NewCaseDirectory("analysis-online-app");
        WriteOnlineEnv(appDirectory);
        var handler = new OnlineChatHandler(extract, merge, assign, qa, sendDelayMilliseconds);
        return ComposeOnline(caseDirectory, epub, appDirectory, handler);
    }

    private static readonly string OnlineExtract =
        """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""";

    private static readonly string OnlineMerge = """{"merges":[]}""";

    private static string AssignAliceBobBob(string user)
    {
        string[] keys = NumberedKeys(user);
        string[] codes = SpeakerCodes(user);
        return AssignmentsJson((keys[0], codes[0]), (keys[1], codes[1]), (keys[2], codes[1]));
    }

    private static string QaAliceAliceBob(string user)
    {
        string[] keys = NumberedKeys(user);
        string[] codes = SpeakerCodes(user);
        return AssignmentsJson((keys[0], codes[0]), (keys[1], codes[0]), (keys[2], codes[1]));
    }

    private static string AssignEverySentenceToFirstSpeaker(string user)
    {
        string[] keys = NumberedKeys(user);
        string[] codes = SpeakerCodes(user);
        return AssignmentsJson(keys.Select(key => (key, codes[0])).ToArray());
    }

    private static readonly Regex NumberedLine =
        new(@"^\[([0-9a-z]+)\] ", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex SpeakerLine =
        new(@"^- ([0-9A-Z]+) = ", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static string[] NumberedKeys(string user)
    {
        int start = user.IndexOf("<numbered_paragraphs>\n", StringComparison.Ordinal)
            + "<numbered_paragraphs>\n".Length;
        int end = user.IndexOf("\n</numbered_paragraphs>", StringComparison.Ordinal);
        return NumberedLine.Matches(user[start..end])
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    private static string[] SpeakerCodes(string user)
    {
        int start = user.IndexOf("<speaker_codes>\n", StringComparison.Ordinal)
            + "<speaker_codes>\n".Length;
        int end = user.IndexOf("\n</speaker_codes>", StringComparison.Ordinal);
        return SpeakerLine.Matches(user[start..end])
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    private static string AssignmentsJson(params (string Key, string Code)[] entries) =>
        "{\"reasoning\":\"x\",\"assignments\":{"
        + string.Join(",", entries.Select(entry => "\"" + entry.Key + "\":\"" + entry.Code + "\""))
        + "}}";

    private sealed record OnlineComposition(
        MainWindowViewModel ViewModel,
        BookWorkflow Workflow,
        OnlineChatHandler Handler,
        string AppDirectory,
        ConfigDocument Document);

    private sealed class OnlineChatHandler(
        string extract,
        string merge,
        Func<string, string> assign,
        Func<string, string>? qa,
        int sendDelayMilliseconds = 0) : HttpMessageHandler
    {
        private int _active;
        private int _maxInFlight;
        private int _extractActive;
        private int _extractMaxInFlight;
        private int _assignActive;
        private int _assignMaxInFlight;

        internal int MaxInFlight => Volatile.Read(ref _maxInFlight);

        internal int ExtractMaxInFlight => Volatile.Read(ref _extractMaxInFlight);

        internal int AssignMaxInFlight => Volatile.Read(ref _assignMaxInFlight);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body);
            IReadOnlyList<string> roles = document.RootElement
                .GetProperty("messages")
                .EnumerateArray()
                .Select(message => message.GetProperty("content").GetString() ?? "")
                .ToArray();
            string user = roles[^1];
            bool isExtract = !user.Contains("<draft_assignments>", StringComparison.Ordinal)
                && !user.Contains("<character_list>", StringComparison.Ordinal)
                && !user.Contains("<speaker_codes>", StringComparison.Ordinal);
            bool isAssign = user.Contains("<speaker_codes>", StringComparison.Ordinal)
                || user.Contains("<draft_assignments>", StringComparison.Ordinal);
            int current = Interlocked.Increment(ref _active);
            int observed = Volatile.Read(ref _maxInFlight);
            while (current > observed
                && Interlocked.CompareExchange(ref _maxInFlight, current, observed) != observed)
            {
                observed = Volatile.Read(ref _maxInFlight);
            }
            int stageCurrent = 0;
            if (isExtract)
            {
                stageCurrent = Interlocked.Increment(ref _extractActive);
                TrackMax(ref _extractMaxInFlight, stageCurrent);
            }
            if (isAssign)
            {
                stageCurrent = Interlocked.Increment(ref _assignActive);
                TrackMax(ref _assignMaxInFlight, stageCurrent);
            }
            try
            {
                if (sendDelayMilliseconds > 0)
                    await Task.Delay(sendDelayMilliseconds, CancellationToken.None).ConfigureAwait(false);
                string content = user.Contains("<draft_assignments>", StringComparison.Ordinal)
                    ? (qa is null ? assign(user) : qa(user))
                    : user.Contains("<character_list>", StringComparison.Ordinal)
                        ? merge
                        : user.Contains("<speaker_codes>", StringComparison.Ordinal)
                            ? assign(user)
                            : extract;
                string payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
            }
            finally
            {
                Interlocked.Decrement(ref _active);
                if (isExtract)
                    Interlocked.Decrement(ref _extractActive);
                if (isAssign)
                    Interlocked.Decrement(ref _assignActive);
            }
        }

        private static void TrackMax(ref int field, int current)
        {
            int observed = Volatile.Read(ref field);
            while (current > observed
                && Interlocked.CompareExchange(ref field, current, observed) != observed)
            {
                observed = Volatile.Read(ref field);
            }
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
        Assert.Contains("extract/block-0", model.BookFailureText, StringComparison.Ordinal);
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
            new OnlineChatHandler(OnlineExtract, OnlineMerge, AssignEverySentenceToFirstSpeaker, null));

        await online.ViewModel.AnalyzeAsync();

        Assert.Contains(".env", online.ViewModel.BookFailureText, StringComparison.Ordinal);
        Assert.Empty(online.ViewModel.ReviewRows);
        Assert.Null(online.Workflow.ReadSnapshot().Analysis);
    }

    [Fact]
    public async Task Online_qa_toggle_off_keeps_the_draft_attribution()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-qa-off");
        OnlineComposition online = ComposeOnlineBook(
            caseDirectory, OnlineExtract, OnlineMerge, AssignAliceBobBob, QaAliceAliceBob);
        online.ViewModel.OnlineQaEnabled = false;

        await online.ViewModel.AnalyzeAsync();
        Assert.True(string.IsNullOrEmpty(online.ViewModel.BookFailureText), online.ViewModel.BookFailureText);
        AnalysisResult result = online.Workflow.ReadSnapshot().Analysis!;
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        Assert.Equal(1, alice.PassageCount);
        Assert.Equal(2, bob.PassageCount);
    }

    [Fact]
    public async Task Online_qa_toggle_on_applies_the_correction()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-qa-on");
        OnlineComposition online = ComposeOnlineBook(
            caseDirectory, OnlineExtract, OnlineMerge, AssignAliceBobBob, QaAliceAliceBob);
        online.ViewModel.OnlineQaEnabled = true;

        await online.ViewModel.AnalyzeAsync();
        Assert.True(string.IsNullOrEmpty(online.ViewModel.BookFailureText), online.ViewModel.BookFailureText);
        AnalysisResult result = online.Workflow.ReadSnapshot().Analysis!;
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        Assert.Equal(2, alice.PassageCount);
        Assert.Equal(CastingPreference.Female, alice.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, alice.PreferenceSource);
        Assert.Equal(CastingPreference.Male, bob.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, bob.PreferenceSource);
    }

    [Fact]
    public async Task Online_quoteless_paragraph_sentences_fall_back_to_the_narrator()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-narration");
        OnlineComposition online = ComposeOnlineBook(
            caseDirectory, OnlineExtract, OnlineMerge, AssignEverySentenceToFirstSpeaker);

        await online.ViewModel.AnalyzeAsync();

        Assert.True(string.IsNullOrEmpty(online.ViewModel.BookFailureText), online.ViewModel.BookFailureText);
        AnalysisResult result = online.Workflow.ReadSnapshot().Analysis!;
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        Assert.Equal(3, alice.PassageCount);
        Assert.Equal(2, result.UnknownSpans.Count);
        Assert.All(result.UnknownSpans, span => Assert.Equal("Text/ch01.xhtml", span.SourceHref));
    }

    [Fact]
    public async Task Online_concurrency_caps_extract_at_the_configured_value()
    {
        // Extract fans out over blocks in parallel under the LLM concurrency cap; assign
        // runs one block at a time because the provider serializes calls against the
        // same entry slot queue-side. 400 long paragraphs exceed one extract block, so
        // two extract calls must overlap while assign stays single-flight.
        string caseDirectory = WorkPaths.NewCaseDirectory("analysis-online-concurrency");
        string epub = OnlineBook(
            caseDirectory,
            "long.epub",
            Enumerable.Range(0, 400).Select(index => $"\"Line {index},\" said Alice. Sentence {index} here with enough words to fill blocks and push the splitter past its budget.").ToArray());
        string appDirectory = WorkPaths.NewCaseDirectory("analysis-online-concurrency-app");
        WriteOnlineEnv(appDirectory);
        var handler = new OnlineChatHandler(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"}]}""",
            """{"merges":[]}""",
            AssignEverySentenceToFirstSpeaker,
            null,
            sendDelayMilliseconds: 50);
        OnlineComposition online = ComposeOnline(
            caseDirectory,
            epub,
            appDirectory,
            handler,
            TestSettings.Config(appDirectory) with { LlmConcurrency = 2 });

        await online.ViewModel.AnalyzeAsync();

        Assert.True(string.IsNullOrEmpty(online.ViewModel.BookFailureText), online.ViewModel.BookFailureText);
        Assert.True(handler.MaxInFlight <= 2, $"in-flight max {handler.MaxInFlight} exceeds cap 2");
        Assert.True(handler.ExtractMaxInFlight > 1, $"extract max {handler.ExtractMaxInFlight} shows no block parallelism");
        Assert.Equal(1, handler.AssignMaxInFlight);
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
