using StoneText.App.Analysis;
using StoneText.App.BookProcessing;
using StoneText.App.ProcessControl;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.VoiceFix;
using StoneText.App.Workflow;
using Xunit;
using Xunit.Abstractions;

namespace StoneText.App.Tests.Analysis;

/// <summary>
/// The real-BookNLP error profile of chapter 243 of The Hundred Reigns: where the big model
/// misattributes dialogue against the hand adjudication in tests/fixtures/real-book-243/.
/// Run doc: tests/fixtures/real-book-243/README.md.
/// Manual only: needs the fetched model cache, the real book fixture, and minutes on CPU.
/// Never a gate — the default tier excludes Tier=Slow, and this test skips unless
/// STONETEXT_RUN_REAL_BOOK_243=1 is set, so -Slow runs stay green without the book.
/// To run: set the variable and run with -Filter 'FullyQualifiedName~RealBook243ErrorProfile'.
/// </summary>
[Trait("Tier", "Slow")]
public sealed class RealBook243ErrorProfile
{
    private const string RunVariable = "STONETEXT_RUN_REAL_BOOK_243";

    private const string FixtureEpub = "real243.epub";

    private readonly ITestOutputHelper _output;

    public RealBook243ErrorProfile(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Big_model_error_profile_against_the_hand_adjudication()
    {
        if (Environment.GetEnvironmentVariable(RunVariable) != "1")
            return;

        string caseDirectory = WorkPaths.NewCaseDirectory("real-book-243");
        string dataRoot = Path.Combine(caseDirectory, "data");
        Directory.CreateDirectory(dataRoot);
        string epub = FixtureEpubPath(caseDirectory);
        var workflow = BookWorkflowFixture.Open(dataRoot, () => "24300000-0000-0000-0000-000000000000",
            (job, cancellation, progress) => RealAnalyze(job, cancellation, progress));
        workflow.Import(epub);
        workflow.Analyze();

        AnalysisResult analysis = workflow.ReadSnapshot().Analysis!;
        Chapter chapter = workflow.ReadSnapshot().Import!.Chapters.Single();
        IReadOnlyList<VoiceFixSegment> segments = VoiceFixPrompt.BuildSegments(chapter, analysis);
        var dialogue = segments.Where(s => s.IsDialogue).ToArray();
        _output.WriteLine($"segments={segments.Count} dialogue={dialogue.Length}");

        // Canonical merge: Coil aliases + the dominant unknown cluster resolve to the
        // adjudicated letters. The scorer matches each dialogue segment's speaker against
        // the hand truth for the quote it carries; narrator gaps are not scored.
        var canon = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Simon"] = "S", ["Magda"] = "M", ["Coil"] = "C", ["Jym Coil"] = "C",
            ["Mr. Coil"] = "C", ["The inventor"] = "C", ["husband"] = "C", ["the man"] = "C",
            ["Bert"] = "B", ["the Crafter"] = "T", ["The mana - group"] = "M",
        };
        string biggestUnknown = analysis.Characters
            .Where(row => (row.DisplayName ?? "").StartsWith("Unknown", StringComparison.Ordinal))
            .OrderByDescending(row => row.Spans.Count).First().CharacterId;
        canon[biggestUnknown] = "M";

        var names = analysis.Characters.ToDictionary(row => row.CharacterId, row => row.DisplayName ?? "?");
        foreach (CharacterReview row in analysis.Characters)
            _output.WriteLine($"row id={row.CharacterId} name={row.DisplayName} passages={row.PassageCount}");
        _output.WriteLine($"unknown_spans={analysis.UnknownSpans.Count}");

        // Score each dialogue segment against the adjudicated quote it carries. A segment
        // carries the quote when the adjudicated quote text occurs inside the segment text;
        // narrator gaps carry no quote and are not scored.
        string[] truth = ReadAdjudication();
        int scored = 0, errors = 0;
        foreach (VoiceFixSegment segment in dialogue)
        {
            string text = chapter.Text[segment.Start..segment.End];
            int quote = FindQuote(text, truth);
            if (quote < 0)
                continue;
            scored++;
            string expected = truth[quote * 2 + 1];
            string gotName = segment.SpeakerId is null ? "?" : names[segment.SpeakerId];
            string got = canon.TryGetValue(gotName, out string? letter) ? letter : "?";
            if (!string.Equals(got, expected, StringComparison.Ordinal))
            {
                errors++;
                _output.WriteLine($"MISMATCH quote={quote} truth={expected} got={gotName} text={text[..Math.Min(70, text.Length)]}");
            }
        }
        _output.WriteLine($"scored={scored} errors={errors}");
    }

    private static string[] ReadAdjudication()
    {
        //-quote index, letter pairs in adjudication.md table order.
        var rows = new List<string>();
        foreach (string line in File.ReadLines(
            Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "real-book-243", "adjudication.md")))
        {
            string trimmed = line.Trim();
            string[] cells = trimmed.Split('|');
            if (cells.Length < 4 || !int.TryParse(cells[1].Trim(), out _))
                continue;
            rows.Add(cells[1].Trim());
            rows.Add(cells[2].Trim());
        }
        return [.. rows];
    }

    private static int FindQuote(string segmentText, string[] truth)
    {
        for (int quote = 0; quote < truth.Length / 2; quote++)
        {
            int index = int.Parse(truth[quote * 2], System.Globalization.CultureInfo.InvariantCulture);
            string key = QuoteKey(index);
            if (key.Length > 0 && segmentText.Contains(key, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    private static string QuoteKey(int index) => index switch
    {
        // Short distinctive substrings per adjudicated quote; full texts live in adjudication.md.
        0 => "perfect memory", 1 => "recall it forever", 2 => "today at seven", 3 => "within our budget",
        4 => "new residence", 5 => "today at ten", 6 => "doesn\u2019t have a Class", 7 => "I know,",
        8 => "built all those things", 9 => "chuckle", 10 => "semi-workable", 11 => "I know!",
        12 => "lightning in a human-shaped bottle", 13 => "you\u2019ll be staying", 14 => "wakes up at dawn",
        15 => "help with the cooking", 16 => "paranoid about germs", 17 => "about the slimes",
        18 => "something of a bookworm", 19 => "monster breeding", 20 => "Truly?",
        21 => "basilisk and a cockatrice", 22 => "trick question", 23 => "related to dragons",
        24 => "stone glare", 25 => "Sorry for rambling", 26 => "Don\u2019t be, I didn",
        27 => "effect of miasma", 28 => "comparative study", 29 => "I\u2019ll take it",
        30 => "as if I were strange", 31 => "rests in a bathtub", 32 => "don\u2019t say you work",
        33 => "about this Bert", 34 => "better for everyone", 35 => "Trust me",
        36 => "quantities I asked for", 37 => "too little sulfur", 38 => "overstepped",
        39 => "Why are you here", 40 => "work at the Pl", 41 => "real reason",
        42 => "meet the Crafter", 43 => "waste of time", 44 => "you\u2019re hired",
        45 => "What?", 46 => "disobeyed", 47 => "put in the wrong quantities",
        48 => "happened between you and", 49 => "How long do you sleep", 50 => "Seven hours",
        51 => "six and work your way", 52 => "brain to cook", 53 => "sustain yourself upstairs",
        54 => "Six hours. No more", 55 => "Yes, sir", 56 => "not eating with us",
        57 => "once a day to avoid wasting time", 58 => "talk to again", 59 => "intense .",
        60 => "human at all sometimes", 61 => "beneath his underwear", 62 => "Good to know",
        63 => "sweetheart in Endymion", 64 => "I… I had", 65 => "split up for good",
        66 => "I see…", 67 => "immigrate to Muse", 68 => "penance", 69 => "different from my home",
        70 => "own issues", 71 => "around on Magesday", 72 => "no need for me",
        73 => "borrow you for the day", 74 => "need your help", 75 => "Like what",
        76 => "cook his food", 77 => "brawl", 78 => "few fights", 79 => "Good.",
        80 => "pushy lately", 81 => "Ludwig Bert I keep hearing", 82 => "complicated.",
        83 => "crook and a swindler", 84 => "take your word", 85 => "Captain Peter",
        86 => "slipped through the cracks", 87 => "study you wanted", 88 => "control group thrived",
        89 => "mana-group\u2019s results", 90 => "Ultrabrimirian", 91 => "non-sentient life arose",
        92 => "countered", 93 => "drained of its mana", 94 => "main argument against the theory",
        95 => "show you something", 96 => "Morning, Jym", 97 => "Morning,",
        98 => "What\u2019s this breed", 99 => "don\u2019t recognize it", 100 => "chickatrices",
        101 => "Chicken hybrids", 102 => "Really?", 103 => "Where did you get them",
        104 => "raised them myself", 105 => "used to be a Rancher", 106 => "better for it",
        107 => "raise these creatures", 108 => "selective breeding", 109 => "worth the effort",
        110 => "excellent for your health", 111 => "two to three each morning", 112 => "could try",
        113 => "yours, isn\u2019t it", 114 => "It is,", 115 => "do more of them once",
        116 => "refuel our treasury", _ => "",
    };

    private static string FixtureEpubPath(string caseDirectory)
    {
        string source = Path.Combine(WorkPaths.RepoRoot, "tests", "fixtures", "real-book-243", FixtureEpub);
        if (!File.Exists(source))
            throw new InvalidOperationException(
                $"The real-book fixture is missing: {source} is not committed. "
                + "It is a hand-built fixture from a private book and ships with the repo.");
        string target = Path.Combine(caseDirectory, FixtureEpub);
        File.Copy(source, target);
        return target;
    }

    private static AnalysisResult RealAnalyze(AnalysisJob job, CancellationToken cancellation, IProgress<WorkerProtocol.AnalysisProgress>? progress)
    {
        string modelsRoot = Path.Combine(WorkPaths.CacheRoot, "worker", "models");
        if (!Directory.Exists(Path.Combine(modelsRoot, "booknlp", "big")))
        {
            throw new InvalidOperationException(
                $"The BookNLP model cache is missing under {modelsRoot}. Run build/Invoke-Fetch.ps1 first.");
        }
        (string python, string scripts) = WorkerRuntimeFixture.EnsureStaged();
        using var jobObject = JobObject.CreateKillOnClose();
        var client = new BookNlpWorkerClient(jobObject);
        client.Run(new WorkerRunOptions
        {
            PythonExecutable = Path.Combine(WorkPaths.CacheRoot, "worker", "runtime", "booknlp", "python.exe"),
            WorkerScript = Path.Combine(scripts, "worker.py"),
            WorkingDirectory = Path.GetDirectoryName(job.InputFile)!,
            ChildEnvironment = job.ChildEnvironment,
            InputFile = job.InputFile,
            OutputDirectory = Path.GetDirectoryName(job.InputFile)!,
            ResultFile = job.ResultFile,
            ModelsRoot = modelsRoot,
            HandshakeTimeout = TimeSpan.FromSeconds(120),
            TotalTimeout = TimeSpan.FromMinutes(30),
        }, cancellation);
        return AnalysisResult.FromJson(File.ReadAllText(job.ResultFile), job.ResultFile);
    }
}
