using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.BookProcessing;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Analysis.Online;

/// <summary>
/// The live online pipeline at the chapter seam: canned extract, merge, and assign stages
/// yield characters with spans and unknown-span routing, QA behavior keeps the draft on
/// failure or opt-out, concurrency stays capped, and wire failures name the entry and block.
/// </summary>
public sealed class OnlineAnalysisRunnerTests
{
    [Fact]
    public async Task Merge_reports_per_vote_progress_under_the_stage_cap()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""",
            """{"assignments":{"0":"S001","1":"S002"}}""",
            sendDelayMilliseconds: 100);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        var stages = new List<string>();
        var progress = new Progress<WorkerProtocol.AnalysisProgress>(update =>
        {
            lock (stages)
            {
                stages.Add(update.Stage);
            }
        });

        await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice. \"Hi,\" said Bob.")],
            Options(wire.AppDirectory),
            progress,
            CancellationToken.None);

        List<string> voteLines;
        lock (stages)
        {
            voteLines = stages.Where(stage => stage.StartsWith("merge vote", StringComparison.Ordinal)).ToList();
        }
        Assert.True(voteLines.Count >= 5, $"expected at least 5 merge vote lines, got {voteLines.Count}");
    }

    [Fact]
    public async Task Canned_stages_yield_characters_with_spans_in_review_shape()
    {
        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello Bob,\" said Alice. \"Hi Alice,\" replied Bob.")],
            Options(wire.AppDirectory));

        Assert.Equal(["Alice", "Bob"], result.Characters.Select(character => character.DisplayName).ToArray());
        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        Assert.Equal([alice.Spans.Single()], alice.Spans);
        Assert.Equal([bob.Spans.Single()], bob.Spans);
        Assert.Equal(2, alice.PassageCount + bob.PassageCount);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Canned_genders_surface_as_evidence_suggestions()
    {
        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello Bob,\" said Alice. \"Hi Alice,\" replied Bob.")],
            Options(wire.AppDirectory));

        CharacterReview alice = result.Characters.Single(character => character.DisplayName == "Alice");
        CharacterReview bob = result.Characters.Single(character => character.DisplayName == "Bob");
        Assert.Equal(CastingPreference.Female, alice.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, alice.PreferenceSource);
        Assert.Equal(new Dictionary<string, string> { ["Alice"] = "female" }, alice.GenderTagByOriginalId);
        Assert.Equal(CastingPreference.Male, bob.Suggestion);
        Assert.Equal(PreferenceSource.GenderTag, bob.PreferenceSource);
    }

    [Fact]
    public async Task Qa_off_keeps_the_draft_when_qa_would_correct()
    {
        FakeWire wire = ScriptedWire(qa: """{"reasoning":"fix","assignments":{"0":"S002"}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice. \"Hi,\" said Bob.")],
            Options(wire.AppDirectory, useQa: false),
            null,
            CancellationToken.None);
        Assert.Equal(
            ["Alice", "Bob"],
            result.Characters.OrderBy(character => character.Spans.Single().CharStart).Select(character => character.DisplayName).ToArray());
        Assert.Equal(
            ["Alice", "Bob"],
            result.Characters.OrderBy(character => character.Spans.Single().CharStart).Select(character => character.CharacterId).ToArray());
    }

    [Fact]
    public async Task Qa_failure_keeps_the_draft()
    {
        FakeWire wire = ScriptedWire(qa: null);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice. \"Hi,\" said Bob.")],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        Assert.Equal(2, result.Characters.Count);
        Assert.Empty(result.UnknownSpans);
    }

    [Fact]
    public async Task Narrator_sentences_land_in_unknown_spans()
    {
        FakeWire wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
            """{"merges":[]}""",
            """{"assignments":{"0":"S001"}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice. The wind moved through the trees.")],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        Assert.Single(result.Characters);
        Assert.Equal("Alice", result.Characters.Single().DisplayName);
        Assert.Single(result.UnknownSpans);
    }

    [Fact]
    public async Task Paragraph_breaks_split_a_fused_quote_from_its_narration()
    {
        string quote = "\"Six hours. No more.\"";
        string narration = "Simon was half-convinced that the man was a secret Chronomancer of some kind.";
        string text = quote + narration;
        Assert.Single(SentenceSplitter.SplitIntoSentences(text));

        FakeWire wire = ScriptedWire();
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisResult plain = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);
        AnalysisResult broken = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", text, null, [quote.Length])],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        Assert.Single(plain.Characters);
        Assert.Equal(2, broken.Characters.Sum(character => character.PassageCount));
        SourceSpan[] spans = broken.Characters
            .SelectMany(character => character.Spans)
            .OrderBy(span => span.CharStart)
            .ToArray();
        Assert.Equal(quote, text.Substring(spans[0].CharStart, spans[0].CharEnd - spans[0].CharStart));
        Assert.Equal(narration, text.Substring(spans[1].CharStart, spans[1].CharEnd - spans[1].CharStart));
    }

    [Fact]
    public async Task Extract_fans_out_under_cap_while_assign_runs_single_flight()
    {
        // Long paragraphs exceed one extract block, so two extract calls overlap under
        // cap 2; assign blocks run one at a time because the provider serializes calls
        // against the same entry slot queue-side.
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"}]}""",
            """{"merges":[]}""",
            """{"assignments":{"0":"S001"}}""",
            sendDelayMilliseconds: 50);
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        string chapterText = string.Join("\n", Enumerable.Range(0, 400).Select(index => $"Sentence {index} here with enough words to fill blocks and push the splitter past its budget."));

        await runner.AnalyzeAsync([new Chapter(0, "Text/ch01.xhtml", chapterText)], Options(wire.AppDirectory, maxConcurrency: 2), null, CancellationToken.None);

        Assert.True(wire.MaxInFlight <= 2, $"in-flight max {wire.MaxInFlight} exceeds cap 2");
        Assert.True(wire.ExtractMaxInFlight > 1, $"extract max {wire.ExtractMaxInFlight} shows no block parallelism");
        Assert.Equal(1, wire.AssignMaxInFlight);
    }

    [Fact]
    public async Task Wire_exhaustion_propagates_naming_entry_and_block()
    {
        var handler = new ScriptedHandler(new ScriptedReply(HttpStatusCode.InternalServerError, "{}"));
        using var http = new HttpClient(handler);
        string appDirectory = WorkPaths.NewCaseDirectory("online-runner-exhaustion");
        var entries = new[] { new OnlineEntry("primary", "https://llm.example.com/v1", "key", "model-x", 16000, 8000, null, null) };
        var runner = new OnlineAnalysisRunner((cap, directory) => new OnlineWireClient(http, entries, cap, directory));

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                new OnlineAnalysisOptions(appDirectory, 2, true, false),
                null,
                CancellationToken.None));

        Assert.Contains("primary", failure.Message, StringComparison.Ordinal);
        Assert.Contains("extract/block-0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_roster_throws_naming_the_block()
    {
        FakeWire wire = new FakeWire(
            """{"characters":[]}""",
            """{"merges":[]}""",
            """{"assignments":{}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                Options(wire.AppDirectory),
                null,
                CancellationToken.None));

        Assert.Contains("extract/block-0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zero_attributed_sentences_throw_naming_the_assign_block()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice"],"gender":"female"}]}""",
            """{"merges":[]}""",
            """{"assignments":{}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);

        AnalysisFailedException failure = await Assert.ThrowsAsync<AnalysisFailedException>(
            () => runner.AnalyzeAsync(
                [new Chapter(0, "Text/ch01.xhtml", "\"Hello,\" said Alice.")],
                Options(wire.AppDirectory),
                null,
                CancellationToken.None));

        Assert.Equal(
            "Online analysis attributed no sentences to any character starting at 'assign/block-0'.",
            failure.Message);
        Assert.Equal(AnalysisFailureKind.WorkerReported, failure.Kind);
    }

    [Fact]
    public async Task Duplicate_canonical_names_across_extract_blocks_yield_one_review_row()
    {
        var wire = new FakeWire(
            """{"characters":[{"canonicalName":"Alice","variations":["Alice","Al"],"gender":"female"}]}""",
            """{"merges":[]}""",
            """{"assignments":{"0":"S001"}}""");
        var runner = new OnlineAnalysisRunner(wire.ClientFactory);
        string chapterText = string.Join(
            "\n",
            Enumerable.Range(0, 600).Select(index => $"Sentence {index} carries enough words to push the extract stage past its block budget."));

        AnalysisResult result = await runner.AnalyzeAsync(
            [new Chapter(0, "Text/ch01.xhtml", chapterText)],
            Options(wire.AppDirectory),
            null,
            CancellationToken.None);

        CharacterReview alice = Assert.Single(result.Characters);
        Assert.Equal("Alice", alice.DisplayName);
        Assert.NotEmpty(alice.Spans);
    }

    private static OnlineAnalysisOptions Options(string appDirectory, bool useQa = true, int maxConcurrency = 2) =>
        new(appDirectory, maxConcurrency, useQa, false);

    private static FakeWire ScriptedWire(string? qa = null) => new(
        """{"characters":[{"canonicalName":"Alice","variations":["Alice","Al"],"gender":"female"},{"canonicalName":"Bob","variations":["Bob"],"gender":"male"}]}""",
        """{"merges":[]}""",
        """{"assignments":{"0":"S001","1":"S002"}}""",
        qa: qa);

    private sealed class FakeWire
    {
        private readonly string _extract;
        private readonly string _merge;
        private readonly string _assign;
        private readonly string _qa;
        private readonly int _sendDelayMilliseconds;
        private int _active;
        private int _maxInFlight;
        private int _extractActive;
        private int _extractMaxInFlight;
        private int _assignActive;
        private int _assignMaxInFlight;

        internal FakeWire(string extract, string merge, string assign, string? qa = null, int sendDelayMilliseconds = 0)
        {
            _extract = extract;
            _merge = merge;
            _assign = assign;
            _qa = qa ?? assign;
            _sendDelayMilliseconds = sendDelayMilliseconds;
            AppDirectory = WorkPaths.NewCaseDirectory("online-runner");
        }

        internal string AppDirectory { get; }

        internal int MaxInFlight => Volatile.Read(ref _maxInFlight);

        internal int ExtractMaxInFlight => Volatile.Read(ref _extractMaxInFlight);

        internal int AssignMaxInFlight => Volatile.Read(ref _assignMaxInFlight);

        internal OnlineWireClient ClientFactory(int cap, string directory)
        {
            var http = new HttpClient(new ChatHandler(SendAsync));
            return new OnlineWireClient(
                http,
                [new OnlineEntry("primary", "https://llm.example.com/v1", "key", "model-x", 16000, 8000, null, null)],
                cap,
                directory);
        }

        private string Route(IReadOnlyList<string> roles)
        {
            string user = roles[^1];
            if (user.Contains("<draft_assignments>", StringComparison.Ordinal))
            {
                return _qa;
            }
            if (user.Contains("<character_list>", StringComparison.Ordinal))
            {
                return _merge;
            }
            if (user.Contains("<speaker_codes>", StringComparison.Ordinal))
            {
                return _assign;
            }
            return _extract;
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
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
            TrackMax(ref _maxInFlight, current);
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
                if (_sendDelayMilliseconds > 0)
                {
                    await Task.Delay(_sendDelayMilliseconds, CancellationToken.None).ConfigureAwait(false);
                }
                string content = Route(roles);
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

    private sealed class ChatHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed record ScriptedReply(HttpStatusCode Status, string Body);

    private sealed class ScriptedHandler(params ScriptedReply[] replies) : HttpMessageHandler
    {
        private readonly Queue<ScriptedReply> _replies = new(replies);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            ScriptedReply reply = _replies.Dequeue();
            return Task.FromResult(new HttpResponseMessage(reply.Status)
            {
                Content = new StringContent(reply.Body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
