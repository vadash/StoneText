using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using StoneText.App.Analysis;
using StoneText.App.Analysis.Online;
using StoneText.App.Speech;
using StoneText.App.Tests.Conversion;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.CarryOver;

public sealed class CarryOverSemanticTests
{
    private static readonly VoiceReference Voice = new("edge", "voice");

    [Fact]
    public async Task Prompt_contains_only_safe_eligible_uncertain_candidates_and_bounded_samples()
    {
        var handler = new Handler(Response(Match("2", "source-2")));
        using var http = new HttpClient(handler);
        using var client = Client(http);
        CarryOverReview review = Review(
            Candidate("2", "Huck", "Finn", CarryOverBand.Alias, aliases: ["Huckleberry"], sourceAliases: ["Huck Finn"], samples: ["Huck said hello."], sourceSamples: ["Finn one.", "Finn two.", "Finn three.", "Finn four."]),
            Candidate("3", "Tom", "Tom", CarryOverBand.Exact),
            Candidate("4", "Minor", "Minor", CarryOverBand.Alias) with { Eligible = false },
            Candidate("", "Drake", "Drake", CarryOverBand.None, importantUnmatched: true),
            Candidate("5", "Applied", "Applied", CarryOverBand.Alias) with { Applied = true, Selected = true },
            Candidate("6", "Stale", "Stale", CarryOverBand.Alias) with { Applied = true, Stale = true },
            Candidate("7", "Ambiguous", "Ambiguous", CarryOverBand.Alias) with { Ambiguous = true },
            Candidate("8", "Contaminated", "Contaminated", CarryOverBand.Alias) with { Contaminated = true },
            Candidate("9", "Conflicted", "Conflicted", CarryOverBand.Alias) with { ConflictReason = "Held by another role." },
            Candidate("10", "Voiceless", "Voiceless", CarryOverBand.Alias) with { Voice = null });

        IReadOnlyList<CarryOverSemanticMatch> matches = await new CarryOverSemanticRunner(client).MatchAsync(review, CancellationToken.None);

        Assert.Single(matches);
        string requestBody = Assert.Single(handler.Requests);
        using JsonDocument document = JsonDocument.Parse(requestBody);
        JsonElement messages = document.RootElement.GetProperty("messages");
        string payload = messages[1].GetProperty("content").GetString()!;
        string promptJson = payload[
            (payload.IndexOf("<data>\n", StringComparison.Ordinal) + "<data>\n".Length)
            ..payload.IndexOf("\n</data>", StringComparison.Ordinal)];
        using JsonDocument promptDocument = JsonDocument.Parse(promptJson);
        JsonElement prompt = promptDocument.RootElement;
        JsonElement candidate = prompt.GetProperty("candidates")[0];
        Assert.Equal(1, prompt.GetProperty("candidates").GetArrayLength());
        Assert.Equal("Huck", candidate.GetProperty("destination_name").GetString());
        Assert.Equal("Finn", candidate.GetProperty("source_name").GetString());
        Assert.Equal("Huckleberry", candidate.GetProperty("destination_aliases")[0].GetString());
        Assert.Equal("Huck Finn", candidate.GetProperty("source_aliases")[0].GetString());
        Assert.Equal("Huck said hello.", candidate.GetProperty("destination_samples")[0].GetString());
        Assert.Equal(3, candidate.GetProperty("source_samples").GetArrayLength());
        Assert.Equal("Finn one.", candidate.GetProperty("source_samples")[0].GetString());
        Assert.Equal("Finn three.", candidate.GetProperty("source_samples")[2].GetString());
        Assert.DoesNotContain("Tom", prompt.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Drake", prompt.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("""{"results":[]}""")]
    [InlineData("""{"results":[{"character_id":"unknown","source_character_id":"source-2","decision":"match","confidence":"high","evidence":"Same alias.","reason":"Names align."}]}""")]
    [InlineData("""{"results":[{"character_id":"2","source_character_id":"source-2","decision":"match","confidence":"high","evidence":"Same alias.","reason":"Names align."},{"character_id":"2","source_character_id":"source-2","decision":"no_match","confidence":"low","evidence":"Different.","reason":"Names differ."}]}""")]
    [InlineData("""{"results":[{"character_id":"2","source_character_id":"source-2","decision":"maybe","confidence":"high","evidence":"Same alias.","reason":"Names align."}]}""")]
    [InlineData("""{"results":[{"character_id":"2","source_character_id":"source-2","decision":"match","confidence":"high","evidence":"","reason":"Names align."}]}""")]
    public async Task Malformed_unknown_incomplete_or_invalid_output_fails(string content)
    {
        var handler = new Handler(ResponseContent(content));
        using var http = new HttpClient(handler);
        using var client = Client(http);

        await Assert.ThrowsAsync<CarryOverSemanticException>(() =>
            new CarryOverSemanticRunner(client).MatchAsync(Review(Candidate("2", "Huck", "Finn", CarryOverBand.Alias)), CancellationToken.None));
    }

    [Fact]
    public async Task High_confidence_safe_alias_promotes_without_selecting_or_applying()
    {
        BookWorkflow workflow = Workflow();
        CarryOverReview review = workflow.ReadSnapshot().CarryOverReview!;
        CarryOverSemanticMatch match = Match("2", "source-2");

        int promoted = workflow.ApplyCarryOverSemanticMatches(review, [match]);

        BookSnapshot book = workflow.ReadSnapshot();
        CarryOverCandidate candidate = book.CarryOverReview!.Candidates.Single();
        Assert.Equal(1, promoted);
        Assert.True(candidate.IsCertain);
        Assert.True(candidate.SemanticPromoted);
        Assert.Equal(["Finn said hello."], candidate.SourceSamples);
        Assert.Equal("Same distinctive alias.", candidate.Evidence);
        Assert.False(candidate.Selected);
        Assert.False(candidate.Applied);
        Assert.Null(book.Cast.StateOf(book.Cast.Roles.Single(role => role.RoleKey == "2"))!.Assignment);
        CarryOverReview? stored = CarryOverReviewStore.Load(book.Import!.Tree);
        Assert.NotNull(stored);
        Assert.True(stored.Candidates.Single().SemanticPromoted);
    }

    [Fact]
    public async Task Apply_throws_when_the_book_became_locked_instead_of_reporting_zero_promotions()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-semantic-locked");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ScriptedProvider(ReadyWorkflow.Catalog(), (request, settings, _) =>
        {
            entered.TrySetResult();
            release.Task.Wait(CancellationToken.None);
            return ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2)(
                request, settings, CancellationToken.None);
        });
        ReadyWorkflow ready = ReadyWorkflow.Create(
            caseDirectory,
            provider,
            requestedConcurrency: 1,
            analysisFactory: chapters =>
            {
                AnalysisResult baseline = ReadyBook.AnalysisForChapters(chapters);
                return baseline.WithCharacters(
                    baseline.Characters.Select(character => character with { PassageCount = 100 }).ToArray());
            });
        BookWorkflow workflow = ready.Workflow;
        VoiceReference tomVoice = new("edge", ReadyBook.TomVoice);
        workflow.AttachCarryOver(
            workflow.ReadSnapshot().Import!.ConversionId,
            new CarryOverSource(
                "previous.json",
                [new CarriedCharacter("source-tom", "Thomas", ["Tom"], "", 100)],
                [new CarriedAssignment("source-tom", "source-tom", tomVoice.Provider, tomVoice.VoiceId, "manual")]));
        Assert.True(workflow.RefreshCarryOverMatches());
        CarryOverReview review = workflow.ReadSnapshot().CarryOverReview!;
        CarryOverCandidate candidate = Assert.Single(review.Candidates);
        Assert.True(candidate.SemanticEligible);

        Task run = workflow.StartConversionAsync(CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(workflow.ReadSnapshot().IsBookLocked);

            Assert.Throws<CarryOverSemanticException>(() =>
                workflow.ApplyCarryOverSemanticMatches(
                    review,
                    [Match(candidate.CharacterId, candidate.SourceCharacterId)]));
            Assert.False(workflow.ReadSnapshot().CarryOverReview!.Candidates.Single().SemanticPromoted);
        }
        finally
        {
            workflow.CancelConversion();
            release.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => run.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void Ambiguous_and_contaminated_candidates_never_promote()
    {
        BookWorkflow workflow = Workflow();
        CarryOverReview before = workflow.ReadSnapshot().CarryOverReview!;
        CarryOverReview unsafeReview = before with
        {
            Candidates = [before.Candidates.Single() with { Ambiguous = true, Contaminated = true }],
        };

        Assert.Throws<CarryOverSemanticException>(() => workflow.ApplyCarryOverSemanticMatches(unsafeReview, [Match("2", "source-2")]));

        Assert.False(workflow.ReadSnapshot().CarryOverReview!.Candidates.Single().SemanticPromoted);
    }

    [Fact]
    public void Duplicate_source_match_results_fail_one_to_one_validation()
    {
        CarryOverReview review = Review(
            Candidate("2", "Huck", "Finn", CarryOverBand.Alias),
            Candidate("3", "Huckleberry", "Finn", CarryOverBand.Alias));

        Assert.Throws<CarryOverSemanticException>(() => CarryOverSemanticRunner.Validate(review, [
            Match("2", "source-2"),
            Match("3", "source-2"),
        ]));
    }

    private static BookWorkflow Workflow()
    {
        string caseDirectory = WorkPaths.NewCaseDirectory("carryover-semantic-workflow");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = EpubBuilder.Book()
            .AddChapter("Text/ch01.xhtml", "Huck said, \"Hello.\"")
            .Build(caseDirectory, "book.epub");
        AnalysisResult analysis = AnalysisResult.FromJson(
            """{"characters":[{"character_id":"2","display_name":"Huckleberry","passage_count":100,"aliases":["Huck"],"spans":[]}]}""",
            "inline");
        TtsCatalogResult catalog = new(
            [new VoiceCatalogRecord(Voice, true, "Voice", null, VoiceGender.Male, VoiceAccent.Us, "revision", true, null)],
            "revision",
            DateTimeOffset.UnixEpoch);
        var workflow = BookWorkflowFixture.Imported(
            epub,
            dataRoot,
            analyzeRun: (_, _, _, _) => analysis,
            providers: ScriptedProviderDescriptions.CastingRegistry(new ScriptedProvider(catalog, NoSynthesis)));
        workflow.RefreshCatalog(CancellationToken.None);
        workflow.AttachCarryOver(
            workflow.ReadSnapshot().Import!.ConversionId,
            new CarryOverSource(
                "previous.json",
                [new CarriedCharacter("source-2", "Finn", ["Huck"], "", 100, Samples: ["Finn said hello."])],
                [new CarriedAssignment("source-2", "source-2", Voice.Provider, Voice.VoiceId, "manual")]));
        workflow.Analyze();
        return workflow;
    }

    private static CarryOverReview Review(params CarryOverCandidate[] candidates) =>
        new("previous.json", candidates, candidates.Count(candidate => !candidate.Eligible));

    private static CarryOverCandidate Candidate(
        string id,
        string name,
        string sourceName,
        CarryOverBand band,
        IReadOnlyList<string>? aliases = null,
        IReadOnlyList<string>? sourceAliases = null,
        IReadOnlyList<string>? samples = null,
        IReadOnlyList<string>? sourceSamples = null,
        bool importantUnmatched = false) =>
        new(
            importantUnmatched ? "" : id,
            importantUnmatched ? id : $"source-{id}",
            importantUnmatched ? "" : name,
            sourceName,
            importantUnmatched ? 0 : 100,
            100,
            importantUnmatched ? 0 : 100,
            importantUnmatched ? 0 : 1,
            1,
            importantUnmatched ? CarryOverBand.None : band,
            Ambiguous: false,
            Contaminated: false,
            Eligible: !importantUnmatched,
            Voice: importantUnmatched ? null : Voice,
            Provenance: importantUnmatched ? null : VoiceProvenance.Manual,
            ConflictReason: null,
            ImportantUnmatched: importantUnmatched,
            Aliases: aliases ?? [],
            SourceAliases: sourceAliases ?? [],
            Samples: samples ?? [],
            SourceSamples: sourceSamples ?? []);

    private static CarryOverSemanticMatch Match(string characterId, string sourceCharacterId) =>
        new(characterId, sourceCharacterId, CarryOverSemanticDecision.Match, CarryOverSemanticConfidence.High, "Same distinctive alias.");

    private static OnlineWireClient Client(HttpClient http) =>
        new(http, [new OnlineEntry("test", "https://llm.example.com/v1", "key", "model", 8000, 2000, 0, null)], 1, ".");

    private static string Response(params CarryOverSemanticMatch[] matches) =>
        ResponseContent(JsonSerializer.Serialize(new
        {
            results = matches.Select(match => new
            {
                character_id = match.CharacterId,
                source_character_id = match.SourceCharacterId,
                decision = match.Decision.ToString().ToLowerInvariant(),
                confidence = match.Confidence.ToString().ToLowerInvariant(),
                evidence = match.Evidence,
            }),
        }));

    private static string ResponseContent(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });

    private sealed class Handler(string body) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? "");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static TtsSynthesisResult NoSynthesis(
        TtsSynthesisRequest request,
        TtsSynthesisSettings settings,
        CancellationToken cancellation) =>
        throw new NotSupportedException("A semantic carry-over test never synthesizes.");
}
