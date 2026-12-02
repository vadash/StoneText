using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StoneText.App.Analysis;

namespace OnlineEval;

internal static class ScoreCommand
{
    private static readonly HashSet<string> ReservedValues = new(StringComparer.Ordinal)
    {
        "N",
        "U",
        "UNKEYED",
    };

    public static int Run(CommandLine command)
    {
        string baselineDirectory = Path.GetFullPath(command.Require("baseline"));
        string candidateDirectory = Path.GetFullPath(command.Require("candidate"));
        string truthPath = Path.GetFullPath(command.Require("truth"));
        string? reportPath = command.Get("report") is { } reportArg ? Path.GetFullPath(reportArg) : null;

        TruthDocument truth = JsonIo.Read<TruthDocument>(truthPath);
        List<RunScore> runScores = [];
        Dictionary<int, string> truthMap = [];
        Dictionary<int, string> baselineMap = [];
        Dictionary<int, string> candidateMap = [];
        int markerIndex = 0;

        foreach ((string run, TruthRun truthRun) in truth.Runs)
        {
            RunDocument baseline = JsonIo.Read<RunDocument>(
                Path.Combine(baselineDirectory, run + ".json"));
            RunDocument candidate = JsonIo.Read<RunDocument>(
                Path.Combine(candidateDirectory, run + ".json"));
            Dictionary<string, string> canon = BuildCanon(truthRun, run);
            Dictionary<string, MarkerFixture> markerFixtures = new(StringComparer.Ordinal);

            MarkerFixture FixtureFor(string fixture)
            {
                if (!markerFixtures.TryGetValue(fixture, out MarkerFixture? context))
                {
                    context = new MarkerFixture(
                        JsonIo.Read<FixtureChapter>(Workspace.FixturePath(fixture)),
                        FindChapter(baseline, fixture, run, "baseline"),
                        FindChapter(candidate, fixture, run, "candidate"));
                    markerFixtures[fixture] = context;
                }

                return context;
            }

            Dictionary<int, string> localTruth = [];
            Dictionary<int, string> localBaseline = [];
            Dictionary<int, string> localCandidate = [];
            List<MarkerScore> markerScores = [];
            for (int index = 0; index < truthRun.Markers.Length; index++)
            {
                TruthMarker marker = truthRun.Markers[index];
                if (!ReservedValues.Contains(marker.Expected) && !canon.ContainsKey(marker.Expected))
                {
                    throw new InvalidOperationException(
                        $"Run '{run}' marker {index} expects '{marker.Expected}', "
                        + "which is not a canonical name, N, U, or UNKEYED.");
                }

                string markerFixture = string.IsNullOrEmpty(marker.Fixture)
                    ? truthRun.Fixture
                    : marker.Fixture;
                MarkerFixture context = FixtureFor(markerFixture);
                int offset = Locate(context.Fixture.Text, marker.Substring, run, index);
                string baselineValue = Resolve(
                    baseline,
                    context.BaselineChapter,
                    offset,
                    baseline: true,
                    canon);
                string candidateValue = Resolve(
                    candidate,
                    context.CandidateChapter,
                    offset,
                    baseline: false,
                    canon);
                localTruth[index] = marker.Expected;
                localBaseline[index] = baselineValue;
                localCandidate[index] = candidateValue;
                truthMap[markerIndex] = marker.Expected;
                baselineMap[markerIndex] = baselineValue;
                candidateMap[markerIndex] = candidateValue;
                markerIndex++;
                markerScores.Add(new MarkerScore
                {
                    Substring = marker.Substring,
                    Expected = marker.Expected,
                    Baseline = baselineValue,
                    Candidate = candidateValue,
                    Why = marker.Why,
                });
            }

            AttributionScore score = AttributionScorer.Score(localTruth, localBaseline, localCandidate);
            runScores.Add(new RunScore
            {
                Run = run,
                Fixture = truthRun.Fixture,
                Score = ToRecord(score),
                BaselineStats = ComputeStats(baseline),
                CandidateStats = ComputeStats(candidate),
                Markers = [.. markerScores],
            });
        }

        AttributionScore overall = AttributionScorer.Score(truthMap, baselineMap, candidateMap);
        ScoreReport report = new()
        {
            Baseline = baselineDirectory,
            Candidate = candidateDirectory,
            Truth = truthPath,
            Overall = ToRecord(overall),
            Runs = [.. runScores],
        };

        List<(string Run, RunStats Stats)> allStats = LoadAllStats(candidateDirectory);
        Print(report, allStats);
        if (reportPath is not null)
        {
            JsonIo.Write(reportPath, report);
            Console.WriteLine();
            Console.WriteLine($"Report written to {reportPath}");
        }

        return 0;
    }

    private static Dictionary<string, string> BuildCanon(TruthRun truthRun, string run)
    {
        Dictionary<string, string> canon = new(StringComparer.Ordinal);
        foreach ((string canonical, string[] aliases) in truthRun.Canon)
        {
            AddAlias(canon, canonical, canonical, run);
            foreach (string alias in aliases)
            {
                AddAlias(canon, alias, canonical, run);
            }
        }

        return canon;
    }

    private static void AddAlias(
        Dictionary<string, string> canon,
        string alias,
        string canonical,
        string run)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            throw new InvalidOperationException($"Run '{run}' canon contains an empty alias.");
        }

        if (canon.TryGetValue(alias, out string? existing)
            && !string.Equals(existing, canonical, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Run '{run}' canon maps '{alias}' to both '{existing}' and '{canonical}'.");
        }

        canon[alias] = canonical;
    }

    private static int FindChapter(RunDocument document, string fixture, string run, string side)
    {
        foreach (ChapterRecord chapter in document.Chapters)
        {
            if (string.Equals(chapter.Fixture, fixture, StringComparison.Ordinal))
            {
                return chapter.Index;
            }
        }

        throw new InvalidOperationException(
            $"Run '{run}' has no chapter fixture '{fixture}' in the {side} capture.");
    }

    private static int Locate(string text, string substring, string run, int index)
    {
        if (substring.Length == 0)
        {
            throw new InvalidOperationException($"Run '{run}' marker {index} has an empty substring.");
        }

        int first = text.IndexOf(substring, StringComparison.Ordinal);
        if (first < 0)
        {
            throw new InvalidOperationException(
                $"Run '{run}' marker {index} substring '{substring}' does not occur in the fixture.");
        }

        if (text.IndexOf(substring, first + 1, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException(
                $"Run '{run}' marker {index} substring '{substring}' occurs more than once in the fixture.");
        }

        return first;
    }

    private static string Resolve(
        RunDocument document,
        int chapterIndex,
        int offset,
        bool baseline,
        Dictionary<string, string> canon)
    {
        CharacterRecord? character = null;
        SpanRecord? characterSpan = null;
        foreach (CharacterRecord row in document.Result.Characters)
        {
            foreach (SpanRecord span in row.Spans)
            {
                if (span.SpineIndex != chapterIndex || !Covers(span.CharStart, span.CharEnd, offset))
                {
                    continue;
                }

                if (characterSpan is null
                    || span.CharStart < characterSpan.CharStart
                    || (span.CharStart == characterSpan.CharStart && span.CharEnd < characterSpan.CharEnd)
                    || (span.CharStart == characterSpan.CharStart
                        && span.CharEnd == characterSpan.CharEnd
                        && string.CompareOrdinal(row.Id, character!.Id) < 0))
                {
                    character = row;
                    characterSpan = span;
                }
            }
        }

        if (character is not null)
        {
            return CanonicalName(character.DisplayName, canon);
        }

        if (document.Result.UnknownSpans.Any(span =>
            span.SpineIndex == chapterIndex && Covers(span.CharStart, span.CharEnd, offset)))
        {
            return "U";
        }

        ChapterRecord chapter = document.Chapters.FirstOrDefault(item => item.Index == chapterIndex)
            ?? throw new InvalidOperationException(
                $"Capture has no chapter index {chapterIndex} for span resolution.");
        if (chapter.Keyed.Any(keyed =>
            keyed.SpineIndex == chapterIndex && Covers(keyed.CharStart, keyed.CharEnd, offset)))
        {
            return baseline ? "ABSENT" : "N";
        }

        return "UNKEYED";
    }

    /// <summary>
    /// Maps a display name to the truth canon. A chapter or occurrence suffix is an identity
    /// disambiguator, so "Grandpa (ch. 1)" still matches a truth marker for "Grandpa" when the
    /// marker sits inside that row's span.
    /// </summary>
    private static string CanonicalName(string displayName, Dictionary<string, string> canon)
    {
        if (canon.TryGetValue(displayName, out string? canonical))
        {
            return canonical;
        }

        string stripped = Regex.Replace(
            displayName,
            @"\s+\((?:ch\.\s*[^)]+|#\d+)\)$",
            string.Empty);
        return !string.Equals(stripped, displayName, StringComparison.Ordinal)
            && canon.TryGetValue(stripped, out canonical)
                ? canonical
                : displayName;
    }

    private static bool Covers(int charStart, int charEnd, int offset) =>
        charStart <= offset && offset < charEnd;

    private static RunStats ComputeStats(RunDocument document)
    {
        int keyedCount = document.Chapters.Sum(chapter => chapter.Keyed.Length);
        int nCount = 0;
        foreach (ChapterRecord chapter in document.Chapters)
        {
            foreach (KeyedRecord keyed in chapter.Keyed)
            {
                if (!OverlapsAnySpan(document, chapter.Index, keyed))
                {
                    nCount++;
                }
            }
        }

        return new RunStats
        {
            Characters = document.Result.Characters.Length,
            UnknownSpans = document.Result.UnknownSpans.Length,
            FailedBlocks = document.Result.FailedBlocks.Length,
            Keyed = keyedCount,
            N = nCount,
        };
    }

    private static bool OverlapsAnySpan(RunDocument document, int chapterIndex, KeyedRecord keyed)
    {
        foreach (CharacterRecord row in document.Result.Characters)
        {
            foreach (SpanRecord span in row.Spans)
            {
                if (span.SpineIndex == chapterIndex && Overlaps(span, keyed))
                {
                    return true;
                }
            }
        }

        foreach (SpanRecord span in document.Result.UnknownSpans)
        {
            if (span.SpineIndex == chapterIndex && Overlaps(span, keyed))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Overlaps(SpanRecord span, KeyedRecord keyed) =>
        span.CharStart < keyed.CharEnd && keyed.CharStart < span.CharEnd;

    private static ScoreRecord ToRecord(AttributionScore score) => new()
    {
        Fixed = score.Fixed,
        Regressed = score.Regressed,
        BaselineErrors = score.BaselineErrors,
        FixedPer100 = score.FixedPer100,
        RegressedPer100 = score.RegressedPer100,
        Net = score.Net,
        PassesCap = score.PassesCap,
    };

    private static void Print(
        ScoreReport report,
        IReadOnlyList<(string Run, RunStats Stats)> allStats)
    {
        StringBuilder output = new();
        output.AppendLine("## Attribution score");
        output.AppendLine();
        output.AppendLine("| Run | Fixed | Regressed | Baseline errors | Fixed / 100 | Regressed / 100 | Passes cap |");
        output.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | :---: |");
        foreach (RunScore run in report.Runs)
        {
            AppendScoreRow(output, run.Run, run.Score);
        }

        AppendScoreRow(output, "**Overall**", report.Overall);
        output.AppendLine();
        output.AppendLine("## Candidate run stats");
        output.AppendLine();
        output.AppendLine("All candidate runs, including runs without truth markers.");
        output.AppendLine();
        output.AppendLine("| Run | Characters | Unknown spans | Failed blocks | Keyed | N |");
        output.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach ((string run, RunStats stats) in allStats)
        {
            output.AppendLine(
                $"| {Escape(run)} | {stats.Characters} | {stats.UnknownSpans} | "
                + $"{stats.FailedBlocks} | {stats.Keyed} | {stats.N} |");
        }

        output.AppendLine();
        output.AppendLine("## Markers");
        output.AppendLine();
        output.AppendLine("| Run | # | Expected | Baseline | Candidate | Outcome | Substring | Why |");
        output.AppendLine("| --- | ---: | --- | --- | --- | --- | --- | --- |");
        foreach (RunScore run in report.Runs)
        {
            for (int index = 0; index < run.Markers.Length; index++)
            {
                MarkerScore marker = run.Markers[index];
                output.AppendLine(
                    $"| {Escape(run.Run)} | {index} | {Escape(marker.Expected)} | "
                    + $"{Escape(marker.Baseline)} | {Escape(marker.Candidate)} | {Outcome(marker)} | "
                    + $"{Escape(marker.Substring)} | {Escape(marker.Why)} |");
            }
        }

        output.AppendLine();
        PrintRating(output, report, allStats);
        Console.Write(output.ToString().Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    private static List<(string Run, RunStats Stats)> LoadAllStats(string candidateDirectory)
    {
        List<(string Run, RunStats Stats)> result = [];
        foreach (string path in Directory.EnumerateFiles(candidateDirectory, "*.json")
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            if (string.Equals(Path.GetFileName(path), "index.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            RunDocument document = JsonIo.Read<RunDocument>(path);
            string run = string.IsNullOrEmpty(document.Run)
                ? Path.GetFileNameWithoutExtension(path)
                : document.Run;
            result.Add((run, ComputeStats(document)));
        }

        return result;
    }

    private static void PrintRating(
        StringBuilder output,
        ScoreReport report,
        IReadOnlyList<(string Run, RunStats Stats)> allStats)
    {
        int total = report.Runs.Sum(run => run.Markers.Length);
        int correct = report.Runs.Sum(run => run.Markers.Count(marker =>
            string.Equals(marker.Candidate, marker.Expected, StringComparison.Ordinal)));
        int speakerLost = report.Runs.Sum(run => run.Markers.Count(marker =>
            !ReservedValues.Contains(marker.Expected)
            && ReservedValues.Contains(marker.Candidate)));
        int failedBlocks = allStats.Sum(item => item.Stats.FailedBlocks);
        int fixedCount = report.Overall.Fixed;
        int regressed = report.Overall.Regressed;
        bool gate = report.Overall.PassesCap;
        double markerPoints = total == 0 ? 0 : 40.0 * correct / total;
        double gatePoints = gate ? 20 : 0;
        double safetyPoints = speakerLost == 0 ? 15 : 0;
        double regressionPoints = regressed == 0 ? 15 : 0;
        double failedPoints = failedBlocks == 0 ? 10 : 0;
        double rating = markerPoints + gatePoints + safetyPoints + regressionPoints + failedPoints;

        output.AppendLine("## Rating");
        output.AppendLine();
        output.AppendLine(
            "Acceptance gate: **" + (gate ? "PASS" : "FAIL") + "**"
            + $" (`fixed` {fixedCount}, `regressed` {regressed}, rule `3 * regressed <= fixed`).");
        output.AppendLine();
        output.AppendLine("| Component | Points | Max | Detail |");
        output.AppendLine("| --- | ---: | ---: | --- |");
        output.AppendLine(
            $"| marker accuracy | {Format(markerPoints)} | 40 | {correct}/{total} exact |");
        output.AppendLine($"| gate | {Format(gatePoints)} | 20 | {(gate ? "pass" : "fail")} |");
        output.AppendLine(
            $"| speaker safety | {Format(safetyPoints)} | 15 | "
            + $"{speakerLost} expected speakers became N, U, or UNKEYED |");
        output.AppendLine(
            $"| regression control | {Format(regressionPoints)} | 15 | {regressed} regressed |");
        output.AppendLine(
            $"| failed blocks | {Format(failedPoints)} | 10 | {failedBlocks} failed blocks |");
        output.AppendLine(
            $"| **Ranking score** | **{Format(rating)}** | **100** | not an acceptance result |");
        output.AppendLine();
        output.AppendLine(
            "The ranking score orders attempts. It does not replace `PassesCap`: "
            + "a failed gate is not shippable.");
    }

    private static string Outcome(MarkerScore marker)
    {
        if (string.Equals(marker.Candidate, marker.Expected, StringComparison.Ordinal))
        {
            return string.Equals(marker.Baseline, marker.Expected, StringComparison.Ordinal)
                ? "ok"
                : "fixed";
        }

        return string.Equals(marker.Baseline, marker.Expected, StringComparison.Ordinal)
            ? "regressed"
            : "still-wrong";
    }

    private static void AppendScoreRow(StringBuilder output, string label, ScoreRecord score)
    {
        output.AppendLine(
            $"| {Escape(label)} | {score.Fixed} | {score.Regressed} | {score.BaselineErrors} | "
            + $"{Format(score.FixedPer100)} | {Format(score.RegressedPer100)} | "
            + $"{(score.PassesCap ? "yes" : "no")} |");
    }

    private static string Format(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Escape(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private sealed record MarkerFixture(
        FixtureChapter Fixture,
        int BaselineChapter,
        int CandidateChapter);
}
